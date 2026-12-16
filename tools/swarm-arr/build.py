"""
Builds the tool, rememb-arr (which it uses) and the unit tests of the code they share, each into its own bin/ folder. Anyone can run this: it doesn't touch
dist/, the copy agents use. Only publish.py does that.

    python tools/swarm-arr/build.py
"""

import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).parent

for project in ("../shared/tests/unit", "../rememb-arr/src", "src"):
    done = subprocess.run(["dotnet", "build", str(HERE / project), "-c", "Release"])
    if done.returncode:
        sys.exit(done.returncode)
