"""
What the tests of every tool share: where build.py put the programs, and an environment of their own for each test, with a
server folder, brain folders and free ports, so that no test meets another's server or the real one.
"""

import json
import os
import socket
from pathlib import Path

TOOLS = Path(__file__).resolve().parent
EXE = ".exe" if os.name == "nt" else ""


def built(program):
    """A program as build.py builds it, in bin/: never the published copy in dist/."""
    return TOOLS / program / "src/bin/Release/net9.0" / f"{program}{EXE}"


def free_port():
    with socket.socket() as probe:
        probe.bind(("localhost", 0))
        return probe.getsockname()[1]


def isolated(root, **settings):
    """
    The caller's environment without any of the suite's variables, and with its own folders under root: server, memory and
    swarm. The server's settings.json gives it free ports, and any settings passed.
    """
    root = Path(root)
    server = root / "server"
    server.mkdir(parents=True, exist_ok=True)
    env = {k: v for k, v in os.environ.items() if not k.startswith(("SWARM_ARR_", "REMEMB_ARR_", "ARR_"))}
    env |= {"ARR_SERVER_HOME": str(server), "REMEMB_ARR_HOME": str(root / "memory"), "SWARM_ARR_HOME": str(root / "swarm")}
    configure(env, port=free_port(), uiPort=free_port(), **settings)
    return env


def configure(env, **changes):
    """Changes the server's settings.json. The idle time applies at once; a new port, from its next start."""
    path = Path(env["ARR_SERVER_HOME"]) / "settings.json"
    settings = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}
    path.write_text(json.dumps(settings | changes), encoding="utf-8")


def url(env):
    return f"http://localhost:{json.loads((Path(env['ARR_SERVER_HOME']) / 'settings.json').read_text(encoding='utf-8'))['port']}/"
