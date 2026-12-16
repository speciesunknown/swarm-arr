"""
Runs build.py, then the unit tests and the ordinary tests on what it built. Anyone can run this: it doesn't touch dist/.
The stress tests and the memory audit take minutes, so they're run on their own.

    python tools/rememb-arr/build-and-test.py
"""

import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).parent

for command in (
    [sys.executable, str(HERE / "build.py")],
    ["dotnet", "test", str(HERE / "../shared/tests/unit"), "-c", "Release", "--no-build"],
    [sys.executable, "-B", str(HERE / "tests" / "test_rememb_arr.py")],
):
    done = subprocess.run(command)
    if done.returncode:
        sys.exit(done.returncode)
