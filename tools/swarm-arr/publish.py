"""
Publishes the tool to dist/, which is the copy agents use. First it stops the server, because a running one locks the
executable. Busy and paused agents use it too, so it refuses while there are any. Runs no tests: run build-and-test.py before it.

HUMANS ONLY. Agents may build and test, but must not publish, with this or any other way. Run it from your own terminal:

    python tools/swarm-arr/publish.py
"""

import json
import os
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).parent

if os.environ.get("CLAUDECODE"):
    sys.exit("Refused: this is running inside Claude Code. Only a human publishes swarm-arr, from their own terminal.")

cli = HERE / "dist" / ("swarm-arr.exe" if os.name == "nt" else "swarm-arr")
if cli.exists():
    agents = subprocess.run([str(cli), "agents", "list", "--format", "json"], capture_output=True, encoding="utf-8")
    if agents.returncode == 0 and any(a["state"] not in ("idle", "silent") for a in json.loads(agents.stdout)):
        sys.exit("Refused: agents are busy or paused. Wait for them, or run: swarm-arr agents signal stop")
    subprocess.run([str(cli), "stop"], capture_output=True)

sys.exit(subprocess.run(["dotnet", "publish", str(HERE / "src"), "-c", "Release", "-o", str(HERE / "dist")]).returncode)
