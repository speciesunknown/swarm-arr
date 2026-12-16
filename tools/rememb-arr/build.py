"""
Builds the tool, its benchmarks, and the unit tests of the code it shares, each into its own bin/ folder. Anyone can run this: it doesn't touch
dist/, the copy agents use. Only publish.py does that.

    python tools/rememb-arr/build.py
"""

import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).parent

# The benchmarks refer to the tool, so building them builds it too.
for project in ("../shared/tests/unit", "tests/benchmarks"):
    done = subprocess.run(["dotnet", "build", str(HERE / project), "-c", "Release"])
    if done.returncode:
        sys.exit(done.returncode)
