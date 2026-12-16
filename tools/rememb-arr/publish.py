"""
Publishes the tool to dist/, which is the copy agents use. First it stops the server, because a running one locks the
executable. Runs no tests: run build-and-test.py before it.

HUMANS ONLY. Agents may build and test, but must not publish, with this or any other way. Run it from your own terminal:

    python tools/rememb-arr/publish.py
"""

import os
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).parent

if os.environ.get("CLAUDECODE"):
    sys.exit("Refused: this is running inside Claude Code. Only a human publishes rememb-arr, from their own terminal.")

cli = HERE / "dist" / ("rememb-arr.exe" if os.name == "nt" else "rememb-arr")
if cli.exists():
    subprocess.run([str(cli), "stop"], capture_output=True)  # the first version had no server, so this may be refused

sys.exit(subprocess.run(["dotnet", "publish", str(HERE / "src"), "-c", "Release", "-o", str(HERE / "dist")]).returncode)
