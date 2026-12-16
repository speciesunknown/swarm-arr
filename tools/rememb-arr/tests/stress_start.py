"""
Stress test of starting the server: many agents at once, each running a command when there's no server, or when it's just
stopping. Every command must work, every change must be saved exactly once, and only one server may be left.

    python tools/rememb-arr/tests/stress_start.py [--agents 32] [--rounds 10]

Run build.py first.
"""

import argparse
import json
import os
import random
import subprocess
import sys
import tempfile
import threading
import time
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

CLI = Path(__file__).resolve().parents[1] / "src/bin/Release/net9.0" / ("rememb-arr.exe" if os.name == "nt" else "rememb-arr")


def run(*args, **env):
    return subprocess.run([str(CLI), *map(str, args)], capture_output=True, encoding="utf-8", env={**os.environ, **env})


def ok(*args):
    done = run(*args)
    check(done.returncode == 0, f"{args} failed: {done.stderr}")
    return json.loads(done.stdout)


def check(condition, message):
    if not condition:
        raise AssertionError(message)


def processes():
    """The IDs of every rememb-arr process on the machine."""
    if os.name == "nt":
        listed = subprocess.run(["tasklist", "/fi", f"imagename eq {CLI.name}", "/fo", "csv", "/nh"], capture_output=True, text=True).stdout
        return {int(line.split('","')[1]) for line in listed.splitlines() if line.startswith('"')}
    listed = subprocess.run(["pgrep", "-x", CLI.name], capture_output=True, text=True).stdout
    return {int(pid) for pid in listed.split()}


def create(name, **env):
    done = run("records", "create", "stress", "item", "--set", f"name={name}", **env)
    return name, None if done.returncode == 0 else done.stderr


def check_saved(results):
    failures = Counter(problem for _, problem in results if problem)
    check(not failures, f"commands failed: {dict(failures)}")
    saved = Counter(r["values"]["name"] for r in ok("records", "list", "stress", "item", "--take", 1000000)["records"])
    wrong = {name: saved[name] for name, _ in results if saved[name] != 1}
    check(not wrong, f"not saved exactly once: {wrong}")


def cold_starts(pool, agents, rounds, others):
    """No server, then everyone at once."""
    slowest = 0
    for number in range(rounds):
        ok("stop")
        check(not ok("status")["running"], "the server is still running after stop")
        began = time.monotonic()
        results = list(pool.map(lambda i: create(f"cold {number}.{i}"), range(agents)))
        slowest = max(slowest, time.monotonic() - began)
        check_saved(results)
        pid = ok("status")["pid"]
        deadline = time.monotonic() + 10
        while (left := processes() - others) != {pid}:  # servers that lost the race need a moment to end
            check(time.monotonic() < deadline, f"round {number}: expected only server {pid}, but found {left}")
            time.sleep(0.2)
    return f"{rounds} rounds of {agents} agents, one server each time; slowest round took {slowest:.1f}s"


def stopping(pool, agents, rounds):
    """Somebody keeps stopping the server while everyone works."""
    done = threading.Event()
    stops = Counter()

    def stop():
        while not done.wait(random.uniform(0, 0.5)):
            result = run("stop")
            stops[result.stdout.strip() if result.returncode == 0 else result.stderr] += 1

    stopper = threading.Thread(target=stop)
    stopper.start()
    try:
        results = list(pool.map(lambda i: create(f"stopping {i}"), range(agents * rounds)))
    finally:
        done.set()
        stopper.join()
    check_saved(results)
    count = sum(n for text, n in stops.items() if text.startswith("{") and json.loads(text).get("stopped"))
    check(count > 1, f"the server was hardly stopped, so this proves nothing: {dict(stops)}")
    return f"{agents * rounds} changes while the server was stopped {count} times, each saved once"


def idling(pool, rounds):
    """The server gives up after a second, just as the next commands arrive."""
    ok("stop")
    results, pids = [], set()
    for number in range(rounds * 2):
        results += pool.map(lambda i: create(f"idle {number}.{i}", REMEMB_ARR_IDLE_SECONDS="1"), range(4))
        status = ok("status")
        if status["running"]:
            pids.add(status["pid"])
        time.sleep(random.uniform(0.8, 1.2))
    check_saved(results)
    check(len(pids) > 1, "the server never stopped by itself, so this proves nothing")
    return f"{len(results)} changes across at least {len(pids)} servers, each saved once"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--agents", type=int, default=32, help="processes at once")
    parser.add_argument("--rounds", type=int, default=10)
    args = parser.parse_args()
    failed = False
    others = processes()  # e.g. the server for your real brains
    with tempfile.TemporaryDirectory() as home, ThreadPoolExecutor(args.agents) as pool:
        os.environ["REMEMB_ARR_HOME"] = home
        os.environ["REMEMB_ARR_FORMAT"] = "json"
        try:
            ok("brains", "create", "stress", "--structure", "item=Name:Text:required")
            for name, test in (
                ("cold starts", lambda: cold_starts(pool, args.agents, args.rounds, others)),
                ("stopping", lambda: stopping(pool, args.agents, args.rounds)),
                ("idling", lambda: idling(pool, args.rounds)),
            ):
                began = time.monotonic()
                try:
                    outcome = f"ok    {name}: {test()}"
                except AssertionError as problem:
                    failed = True
                    outcome = f"FAIL  {name}: {problem}"
                print(f"{outcome} [{time.monotonic() - began:.0f}s]", flush=True)
        finally:
            run("stop")  # or it would keep the folder in use
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
