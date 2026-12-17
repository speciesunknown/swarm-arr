"""
Stands in for Claude Code in the tests: its background sessions, kept in the folder $FAKE_CLAUDE. A session takes a prompt
and "works" by doing what the task in it says, one step a line; then it's idle until it's given another, by attach. It runs
its hooks when Claude Code would: on each prompt, before each step (for a tool call), and when a turn ends.

    hello           say hello, with the command in the prompt
    badhello        say hello with the wrong passphrase
    report TEXT     report a status
    wait FILE       wait until the file exists
    ask FILE        the same, but as if for permission
    exit            end the session
"""

import json
import os
import re
import signal
import subprocess
import sys
import time
import uuid
from pathlib import Path

HOME = Path(os.environ["FAKE_CLAUDE"])


def read(path):
    """A file that another process may be replacing right now; None if there isn't one."""
    for _ in range(100):
        try:
            return path.read_text(encoding="utf-8")
        except FileNotFoundError:
            return None
        except PermissionError:
            time.sleep(0.01)
    raise TimeoutError(path)


def write(path, text):
    new = path.with_name(path.name + f".{uuid.uuid4().hex}")
    new.write_text(text, encoding="utf-8", newline="\n")
    for _ in range(100):
        try:
            return os.replace(new, path)
        except PermissionError:
            time.sleep(0.01)
    raise TimeoutError(path)


def option(args, name):
    return args[args.index(name) + 1]


def start(args):
    if (Path.cwd() / "untrusted").exists():
        sys.exit("Workspace not trusted.")
    session = uuid.uuid4().hex[:8]
    HOME.mkdir(exist_ok=True)
    write(HOME / f"{session}.args", json.dumps(args))
    write(HOME / f"{session}.status", "busy")
    if (Path.cwd() / "unlisted").exists():  # like the real one, just after a start: it doesn't list the session yet
        write(HOME / f"{session}.unlisted", "")
    if (Path.cwd() / "pidless").exists():  # like the real one, just after a start: it lists the session before its process
        write(HOME / f"{session}.pidless", "")
    # A hidden console, not none: without one to share, each command it runs would open a window of its own.
    detached = {"creationflags": subprocess.CREATE_NO_WINDOW | subprocess.CREATE_NEW_PROCESS_GROUP} if os.name == "nt" else {"start_new_session": True}
    process = subprocess.Popen([sys.executable, "-B", __file__, "session", session], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, **detached)
    write(HOME / f"{session}.pid", str(process.pid))
    print(f"Starting background service…\nbackgrounded · {session} · {option(args, '--name')}\n  claude agents             list sessions")


def listing():
    sessions = []
    for path in HOME.glob("*.args"):
        if path.with_suffix(".unlisted").exists():
            continue
        if path.with_suffix(".pidless").exists():
            sessions.append({"id": path.stem, "kind": "background", "status": "starting"})
            continue
        pid, status = read(path.with_suffix(".pid")), read(path.with_suffix(".status"))
        alive = {"pid": int(pid), "status": status.split(":")[0]} if pid else {"state": "stopped"}
        if status.startswith("waiting:"):
            alive["waitingFor"] = status[8:]
        sessions.append({"id": path.stem, "kind": "background", **alive})
    print(json.dumps([*sessions, {"pid": 1, "kind": "interactive", "status": "busy"}]))


def stop(session):
    pid = int(read(HOME / f"{session}.pid"))
    if os.name == "nt":
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(pid)], capture_output=True)
    else:
        os.killpg(pid, signal.SIGKILL)
    (HOME / f"{session}.pid").unlink()


def attach(session):
    """Gives the session what's on standard input as a prompt."""
    print(f"attached to {session}", flush=True)
    if typed := sys.stdin.read().strip():
        write(HOME / f"{session}.typed", "# Task\n" + typed)


def work(session):
    args = json.loads(read(HOME / f"{session}.args"))
    settings = json.loads(read(Path(option(args, "--settings"))))
    # Like the real one, it can't be relied on to have the environment it was started with.
    os.environ["REMEMB_ARR_ACTOR"] = os.environ["SWARM_ARR_ACTOR"] = "another session"
    os.environ.update(settings["env"])
    log = open(HOME / f"{session}.log", "w", encoding="utf-8")
    prompt = args[args.index("--") + 1]
    cli, agent, passphrase = re.search(r"^ +(\S+) agents hello (\d+) --passphrase (\S+)$", prompt, re.M).groups()

    def say(**message):
        print(json.dumps(message), file=log, flush=True)

    def swarm(*command):
        done = subprocess.run([cli, *command], capture_output=True, encoding="utf-8", stdin=subprocess.DEVNULL)
        say(type="ran", command=command[:2], exit=done.returncode, errors=done.stderr)

    def hook(event):
        """Returns whether it blocked the event."""
        command = settings["hooks"][event][0]["hooks"][0]["command"]
        # Its path may be quoted for Bash, which this isn't; the test's path needs no quotes.
        done = subprocess.run(command.split(), capture_output=True, encoding="utf-8", stdin=subprocess.DEVNULL)
        if not done.stdout:
            return False
        answer = json.loads(done.stdout)
        if "decision" in answer:
            say(type="told", by=event, text=answer["reason"])
            return True
        assert answer["hookSpecificOutput"]["hookEventName"] == event
        say(type="told", by=event, text=answer["hookSpecificOutput"]["additionalContext"])
        return False

    def until(path, status):
        write(HOME / f"{session}.status", status)
        while not Path(path).exists():
            time.sleep(0.05)
        write(HOME / f"{session}.status", "busy")

    say(type="started", args=args, instructions=read(Path(option(args, "--append-system-prompt-file"))), prompt=prompt, cwd=os.getcwd(), actor=os.environ["REMEMB_ARR_ACTOR"])
    steps = prompt.split("Then do your task:")[1]
    while True:
        hook("UserPromptSubmit")
        for step in steps.strip().splitlines():
            verb, _, rest = step.strip().partition(" ")
            if verb in ("hello", "badhello", "report"):
                hook("PreToolUse")
            if verb == "hello":
                swarm("agents", "hello", agent, "--passphrase", passphrase)
            elif verb == "badhello":
                swarm("agents", "hello", agent, "--passphrase", "00000000-0000-0000-0000-000000000000")
            elif verb == "report":
                swarm("agents", "report", agent, "--status", rest)
            elif verb == "wait":
                until(rest, "busy")
            elif verb == "ask":
                until(rest, "waiting:permission prompt")
            elif verb == "exit":
                (HOME / f"{session}.pid").unlink()
                return
        while hook("Stop"):
            pass
        write(HOME / f"{session}.status", "idle")
        typed = HOME / f"{session}.typed"
        while not typed.exists():
            time.sleep(0.05)
        steps = read(typed)
        typed.unlink()
        write(HOME / f"{session}.status", "busy")


sys.stdout.reconfigure(encoding="utf-8")
match sys.argv[1:]:
    case ["--bg", *_]:
        start(sys.argv[1:])
    case ["agents", "--json", "--all"]:
        listing()
    case ["stop", session]:
        stop(session)
    case ["attach", session]:
        attach(session)
    case ["session", session]:
        work(session)
    case _:
        sys.exit(f"unknown arguments: {sys.argv[1:]}")
