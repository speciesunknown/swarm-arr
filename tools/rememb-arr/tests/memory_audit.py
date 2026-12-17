"""
Memory audit: spams a throwaway brain with thousands of changes and watches how much memory the server uses.

    python tools/rememb-arr/tests/memory_audit.py [--changes 5000] [--rounds 5] [--workers 16]

Every round updates the same records, so the server has no reason to keep more after one round than after another. It
fails if memory keeps climbing, if the peak is too high, or if memory isn't handed back once the work stops. It never
builds anything.
"""

import argparse
import json
import os
import subprocess
import sys
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import testing  # noqa: E402

CLI = testing.built("rememb-arr")
SERVER = testing.built("arr-server")
RECORDS = 500
SETTLE_SECONDS = 8  # the server hands memory back 5 seconds after the last command
MEGABYTE = 1024 * 1024


def run(*args):
    done = subprocess.run([str(CLI), *map(str, args)], capture_output=True, encoding="utf-8")
    if done.returncode:
        sys.exit(f"{args[:2]} failed: {done.stderr}")
    return json.loads(done.stdout)


def memory():
    """Megabytes: the process's private memory, and the part .NET's heap is using."""
    status = run("status")
    if not status["running"]:
        sys.exit("the server stopped during the audit")
    return status["privateBytes"] / MEGABYTE, status["heapBytes"] / MEGABYTE


class Peak:
    """The most private memory seen while it's open, looking about five times a second."""

    def __enter__(self):
        self.highest = 0
        self.done = threading.Event()
        self.thread = threading.Thread(target=self.watch)
        self.thread.start()
        return self

    def watch(self):
        while not self.done.wait(0.2):
            self.highest = max(self.highest, memory()[0])

    def __exit__(self, *_):
        self.done.set()
        self.thread.join()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--changes", type=int, default=5000, help="in all")
    parser.add_argument("--rounds", type=int, default=5)
    parser.add_argument("--workers", type=int, default=16, help="processes at once")
    parser.add_argument("--max-settled", type=int, default=30, help="MB allowed once the work stops")
    parser.add_argument("--max-peak", type=int, default=100, help="MB allowed during the work")
    parser.add_argument("--max-growth", type=int, default=5, help="MB allowed between the second round and the last")
    args = parser.parse_args()
    if args.rounds < 3:
        parser.error("it takes at least 3 rounds to see whether memory climbs")

    with tempfile.TemporaryDirectory() as home, ThreadPoolExecutor(args.workers) as pool:
        os.environ.clear()
        os.environ.update(testing.isolated(home) | {"REMEMB_ARR_HOME": home})  # its own server, folders and ports
        os.environ["REMEMB_ARR_FORMAT"] = "json"
        try:
            run("brains", "create", "audit", "--structure", "item=Name:Text:required,Body:Text,Count:Int")
            batch = Path(home) / "batch.json"
            batch.write_text(json.dumps([{"name": f"item {i}", "body": "x" * 500, "count": 0} for i in range(RECORDS)]), encoding="utf-8")
            ids = [r["id"] for r in run("records", "create", "audit", "item", "--json", f"@{batch}")]
            time.sleep(SETTLE_SECONDS)
            print(f"{'':>14}{'settled':>10}{'heap':>10}{'peak':>10}   (MB)")
            print("{:>14}{:>10.1f}{:>10.1f}".format(f"{RECORDS} records", *memory()), flush=True)

            each = args.changes // args.rounds
            settled, peaks = [], []
            for number in range(1, args.rounds + 1):
                with Peak() as peak:
                    list(pool.map(lambda i: run("records", "update", "audit", "item", ids[i % RECORDS],
                                                "--set", f"count={number * each + i}", "--set", f"body={str(i) * 100}"), range(each)))
                time.sleep(SETTLE_SECONDS)
                private, heap = memory()
                settled.append(private)
                peaks.append(peak.highest)
                print(f"{number * each:>6} changes{private:>10.1f}{heap:>10.1f}{peak.highest:>10.1f}", flush=True)
            size = (Path(home) / "audit.db").stat().st_size / MEGABYTE
            commands = run("status")["commands"]
        finally:
            subprocess.run([str(CLI), "stop"], capture_output=True)  # or it would keep the folder in use

    print(f"\n{commands} commands served; the brain's file is {size:.1f} MB")
    growth = settled[-1] - settled[1]
    failed = False
    for what, value, limit in (("settled", max(settled), args.max_settled), ("peak", max(peaks), args.max_peak), ("growth", growth, args.max_growth)):
        failed |= value > limit
        print(f"{'FAIL' if value > limit else 'ok':<6}{what}: {value:.1f} MB (limit {limit})")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
