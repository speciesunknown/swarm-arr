"""
Brute force: tries to make changes to a brain overlap, with many rememb-arr processes at once, and checks that they
happened one at a time. It takes minutes, so it isn't part of the ordinary tests. Run build.py first.

    python tools/rememb-arr/tests/stress_linear.py [--workers 32] [--each 25]
"""

import argparse
import json
import os
import subprocess
import sys
import tempfile
import time
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import testing  # noqa: E402

CLI = testing.built("rememb-arr")
SERVER = testing.built("arr-server")
BRAIN = "stress"


def start(*args):
    return subprocess.Popen([str(CLI), *map(str, args)], stdout=subprocess.PIPE, stderr=subprocess.PIPE, encoding="utf-8")


def call(*args):
    """(result, None), or (None, the first error's rule)."""
    process = start(*args)
    out, err = process.communicate()
    if process.returncode == 0:
        return json.loads(out), None
    try:
        first = json.loads(err)["errors"][0]
    except ValueError:
        raise AssertionError(f"crashed: {err}") from None
    rule = first.get("rule")
    return None, first["message"] if rule in (None, "storage") else rule


TURNED_AWAY = Counter()  # message: how many changes were refused only because the brain was busy


def is_busy(problem):
    return problem is not None and "database is locked" in problem


def patiently(*args):
    """As call, but tries again when turned away because the brain is busy."""
    while True:
        result, problem = call(*args)
        if not is_busy(problem):
            return result, problem
        TURNED_AWAY[problem] += 1


def ok(*args):
    result, problem = patiently(*args)
    assert problem is None, f"{args}: {problem}"
    return result


def check(condition, message):
    if not condition:
        raise AssertionError(message)


def blind_writes(pool, workers, each):
    """Everyone overwrites one field. Its history must be one unbroken chain, in an order that fits when each ran."""
    id_ = ok("records", "create", BRAIN, "item", "--set", "name=start")["id"]

    def write(i):
        began = time.monotonic()
        _, problem = call("records", "update", BRAIN, "item", id_, "--set", f"name=w{i}")
        return f"w{i}", began, time.monotonic(), problem

    done = list(pool.map(write, range(workers * each)))
    busy = [p for *_, p in done if is_busy(p)]
    TURNED_AWAY.update(busy)
    check(all(p is None or is_busy(p) for *_, p in done), f"unexpected: {Counter(p for *_, p in done if p)}")
    done = [d for d in done if d[3] is None]  # a write that was turned away must not be in the log
    history = ok("records", "history", BRAIN, "item", id_)
    check([h["version"] for h in history] == list(range(1, len(done) + 2)), "versions have gaps or repeats")
    links = [h["changes"][0] for h in history]
    check(all(b["from"] == a["to"] for a, b in zip(links, links[1:])), "a change didn't start from the one before it")
    check(sorted(x["to"] for x in links[1:]) == sorted(name for name, *_ in done), "a write is missing or repeated")
    check([h["at"] for h in history] == sorted(h["at"] for h in history), "timestamps go backwards")
    times = {name: (began, ended) for name, began, ended, _ in done}
    latest_start = 0
    for name in (x["to"] for x in links[1:]):
        began, ended = times[name]
        check(ended >= latest_start, f"{name} finished before an earlier change in the log had started")
        latest_start = max(latest_start, began)
    waits = sorted(ended - began for _, began, ended, _ in done)
    return f"{len(done)} writes saved, {len(busy)} turned away, one unbroken chain; slowest took {waits[-1]:.1f}s, median {waits[len(waits) // 2]:.1f}s"


def counter(pool, workers, each, guarded):
    """Everyone reads a number and writes it back plus one. Guarded by --version, none may be lost."""
    id_ = ok("records", "create", BRAIN, "item", "--set", "name=counter", "--set", "count=0")["id"]

    def add(_):
        refused = 0
        while True:
            record = ok("records", "get", BRAIN, "item", id_)
            guard = ["--version", record["version"]] if guarded else []
            _, problem = patiently("records", "update", BRAIN, "item", id_, "--set", f"count={record['values']['count'] + 1}", *guard)
            if problem is None:
                return refused
            check(problem == "conflict", f"unexpected: {problem}")
            refused += 1

    total = workers * each
    refused = sum(pool.map(add, range(total)))
    count = ok("records", "get", BRAIN, "item", id_)["values"]["count"]
    if guarded:
        check(count == total, f"{total} additions, but the count is {count}")
        return f"{total} additions, count is {count}; {refused} stale writes refused and retried"
    check(count < total, "nothing was lost without --version, so this load doesn't overlap and proves nothing")
    return f"{total} additions, count is only {count}: the load really does overlap"


def references(pool, rounds):
    """Deleting a tag races with using it. Exactly one may win, so no item ever points at a deleted tag."""
    won = Counter()
    for i in range(rounds):
        tag = ok("records", "create", BRAIN, "tag", "--set", f"name=t{i}")["id"]
        delete = pool.submit(patiently, "records", "delete", BRAIN, "tag", tag)
        use = pool.submit(patiently, "records", "create", BRAIN, "item", "--set", f"name=user{i}", "--set", f"tag={tag}")
        outcome = delete.result()[1], use.result()[1]
        check(outcome in ((None, "reference"), ("in-use", None)), f"round {i}: {outcome}")
        deleted = outcome[0] is None
        won["delete" if deleted else "use"] += 1
    return f"{rounds} races, always one winner: {dict(won)}"


def schema(pool, changes):
    """Adding fields races with creating records."""
    before = ok("structures", "get", BRAIN, "item")
    jobs = []
    for i in range(changes):
        jobs.append(pool.submit(patiently, "structures", "patch", BRAIN, "item", "--add-field", f"Extra {i}:Int"))
        jobs.append(pool.submit(patiently, "records", "create", BRAIN, "item", "--set", f"name=during{i}"))
    problems = Counter(p for p in (j.result()[1] for j in jobs) if p)
    check(not problems, f"changes failed: {problems}")
    after = ok("structures", "get", BRAIN, "item")
    check(after["version"] == before["version"] + changes, "structure versions have gaps or repeats")
    orders = [f["order"] for f in after["fields"]]
    check(len(orders) == len(before["fields"]) + changes and len(set(orders)) == len(orders), "a field is missing, or two took the same place")
    check(after["records"] == before["records"] + changes, "a record is missing")
    return f"{changes} schema changes among {changes} creates, none lost"


def kills(rounds, batch=2000):
    """
    The server is killed at every stage of saving a batch. All of it or none must be saved, and all of it if the caller
    was told so.
    """
    path = Path(os.environ["REMEMB_ARR_HOME"]) / "batch.json"
    path.write_text(json.dumps([{"name": f"batch {i}"} for i in range(batch)]), encoding="utf-8")

    def count():
        return ok("structures", "get", BRAIN, "item")["records"]

    began = time.monotonic()
    ok("records", "create", BRAIN, "item", "--json", f"@{path}")
    usual = time.monotonic() - began
    outcomes = Counter()
    for i in range(rounds):
        call("stop")
        server = subprocess.Popen([str(SERVER)], stdout=subprocess.PIPE, stderr=subprocess.PIPE, encoding="utf-8")
        time.sleep(1)  # so that it's this server that count() reaches, not one it starts itself
        before = count()
        check(server.poll() is None, "the test's own server didn't start")
        client = start("records", "create", BRAIN, "item", "--json", f"@{path}")
        time.sleep(usual * 1.2 * i / rounds)
        server.kill()
        server.communicate()
        client.communicate()
        added = count() - before  # this starts a new server
        check(added in (0, batch), f"round {i}: {added} of {batch} records were saved")
        check(client.returncode != 0 or added == batch, f"round {i}: the caller was told it was saved, but it wasn't")
        outcomes["saved" if added else "not saved"] += 1
    check(len(outcomes) == 2, f"the kills weren't spread over the whole run, so this proves nothing: {dict(outcomes)}")
    return f"server killed {rounds} times: {dict(outcomes)}, never part of a batch"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--workers", type=int, default=32, help="processes at once")
    parser.add_argument("--each", type=int, default=25, help="changes per worker")
    args = parser.parse_args()
    failed = False
    with tempfile.TemporaryDirectory() as home, ThreadPoolExecutor(args.workers) as pool:
        os.environ.clear()
        os.environ.update(testing.isolated(home) | {"REMEMB_ARR_HOME": home})  # its own server, folders and ports
        os.environ["REMEMB_ARR_FORMAT"] = "json"
        ok("brains", "create", BRAIN, "--structure", "item=Name:Text:required,Count:Int,Tag:Reference:tag", "--structure", "tag=Name:Text:required")
        for name, run in (
            ("blind writes", lambda: blind_writes(pool, args.workers, args.each)),
            ("control: unguarded counter", lambda: counter(pool, args.workers, 4, guarded=False)),
            ("guarded counter", lambda: counter(pool, args.workers, 4, guarded=True)),
            ("references", lambda: references(pool, args.workers * 2)),
            ("schema changes", lambda: schema(pool, args.workers * 2)),
            ("kills", lambda: kills(30)),
        ):
            began = time.monotonic()
            try:
                outcome = f"ok    {name}: {run()}"
            except AssertionError as problem:
                failed = True
                outcome = f"FAIL  {name}: {problem}"
            print(f"{outcome} [{time.monotonic() - began:.0f}s]", flush=True)
        call("stop")  # or it would keep the folder in use
    if TURNED_AWAY:
        failed = True
        print(f"FAIL  nobody turned away: {dict(TURNED_AWAY)}")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
