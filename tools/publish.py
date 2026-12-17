"""
Publishes every program to its tool's dist/ folder, which is the copy agents use: rememb-arr, swarm-arr, arr-server,
arr-ui, and on Windows arr-tray. Busy and paused agents use them, so it refuses while there are any. First it stops the
published server and every other published program, because a running one keeps its files in use; then it empties each
dist/ folder, so nothing from an older version is left; and afterwards it starts the tray again if it was running. The
development set and anything run from bin/ are left alone. Runs no tests: run build-and-test.py before it.

HUMANS ONLY. Agents may build and test, but must not publish, with this or any other way. Run it from your own terminal:

    python tools/publish.py
"""

import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

TOOLS = Path(__file__).resolve().parent
EXE = ".exe" if os.name == "nt" else ""
PROGRAMS = ["rememb-arr", "swarm-arr", "arr-server", "arr-ui", *(["arr-tray"] if os.name == "nt" else [])]

if os.environ.get("CLAUDECODE"):
    sys.exit("Refused: this is running inside Claude Code. Only a human publishes, from their own terminal.")


def published(program):
    return TOOLS / program / "dist" / f"{program}{EXE}"


def running():
    """{process id: executable} for every program running from a dist/ folder."""
    if os.name == "nt":
        listed = subprocess.run(
            ["powershell", "-NoProfile", "-Command",
             "Get-CimInstance Win32_Process | Where-Object ExecutablePath | Select-Object ProcessId, ExecutablePath | ConvertTo-Json"],
            capture_output=True, encoding="utf-8").stdout.strip()
        found = json.loads(listed or "[]")
        found = [found] if isinstance(found, dict) else found
        paths = {p["ProcessId"]: Path(p["ExecutablePath"]) for p in found}
    else:
        paths = {}
        for entry in Path("/proc").glob("[0-9]*/exe"):
            try:
                paths[int(entry.parent.name)] = entry.resolve()
            except OSError:
                pass
    mine = {str(published(p)).lower() for p in PROGRAMS}
    return {pid: path for pid, path in paths.items() if str(path).lower() in mine}


def refuse_if_agents_are_working():
    swarm = published("swarm-arr")
    if not swarm.exists():
        return
    agents = subprocess.run([str(swarm), "agents", "list", "--format", "json"], capture_output=True, encoding="utf-8")
    if agents.returncode == 0 and any(a["state"] not in ("idle", "silent") for a in json.loads(agents.stdout)):
        sys.exit("Refused: agents are busy or paused. Wait for them, or run: swarm-arr agents signal stop")


def stop_published():
    """Stops the published server politely, so what's queued is finished, then ends whatever else runs from dist/."""
    # arr-server, and before it, each tool's own server
    for program in ("arr-server", "rememb-arr", "swarm-arr"):
        if published(program).exists():
            subprocess.run([str(published(program)), "stop"], capture_output=True)
    deadline = time.monotonic() + 30
    while (left := running()) and any(path.stem == "arr-server" for path in left.values()) and time.monotonic() < deadline:
        time.sleep(0.5)
    for pid, path in running().items():
        print(f"publish.py: stopping {path.name} ({pid})")
        if os.name == "nt":
            subprocess.run(["taskkill", "/PID", str(pid), "/F"], capture_output=True)
        else:
            subprocess.run(["kill", str(pid)], capture_output=True)
    deadline = time.monotonic() + 10
    while running():
        if time.monotonic() > deadline:
            sys.exit(f"Refused: these won't stop: {running()}")
        time.sleep(0.25)


def main():
    refuse_if_agents_are_working()
    tray_was_running = any(path.stem == "arr-tray" for path in running().values())

    sys.path.insert(0, str(TOOLS))
    import build  # noqa: E402

    if build.page():
        sys.exit("the page didn't build")
    stop_published()
    for program in PROGRAMS:
        dist = TOOLS / program / "dist"
        if dist.exists():
            shutil.rmtree(dist)
        done = subprocess.run(["dotnet", "publish", str(TOOLS / program / "src"), "-c", "Release", "-o", str(dist)])
        if done.returncode:
            sys.exit(done.returncode)
    if tray_was_running:
        subprocess.Popen([str(published("arr-tray"))], close_fds=True, creationflags=getattr(subprocess, "DETACHED_PROCESS", 0))
        print("publish.py: started the tray again")
    print("publish.py: published " + ", ".join(PROGRAMS))


if __name__ == "__main__":
    main()
