"""
Runs build.py, then the unit tests and every tool's tests on what it built. Anyone can run this: it doesn't touch dist/.
rememb-arr's stress tests and memory audit take minutes, so they're run on their own.

    python tools/build-and-test.py
"""

import subprocess
import sys
from pathlib import Path

TOOLS = Path(__file__).resolve().parent

for command in (
    [sys.executable, str(TOOLS / "build.py")],
    ["dotnet", "test", str(TOOLS / "shared/tests/unit"), "-c", "Release", "--no-build"],
    [sys.executable, "-B", str(TOOLS / "rememb-arr/tests/test_rememb_arr.py")],
    [sys.executable, "-B", str(TOOLS / "swarm-arr/tests/test_swarm_arr.py")],
    [sys.executable, "-B", str(TOOLS / "arr-server/tests/test_arr_server.py")],
    [sys.executable, "-B", str(TOOLS / "arr-ui/tests/test_arr_ui.py")],
):
    done = subprocess.run(command)
    if done.returncode:
        sys.exit(done.returncode)
