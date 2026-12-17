"""
The development set: the programs build.py built (bin/, never dist/), on brains of their own. Everything runs with --dev,
so the brains are in ~/.rememb-arr-dev and ~/.swarm-arr-dev, the server is on port 7754 and the page on 7755. It never
touches the real brains, and agents and people can start, fill, look at and stop it whenever they like.

Agents started in it are played by swarm-arr's fake_claude.py, so they cost nothing, unless up is given --real.

    python tools/dev.py up [--real]     start the server and the page (no browser); prints the page's address
    python tools/dev.py seed            fill it with example memories, brains, agents and mail, unless it has them
    python tools/dev.py shot [OUT.png] [--click TEXT]... [--width N] [--height N]
                                        a headless screenshot of the page, with Playwright and the installed Edge or Chrome
                                        (default: ~/.claude/tmp/arr-ui.png); starts the set if need be
    python tools/dev.py down            stop its agents, the page and the server
    python tools/dev.py status
"""

import json
import os
import shutil
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

TOOLS = Path(__file__).resolve().parent
EXE = ".exe" if os.name == "nt" else ""
FAKE_CLAUDE = TOOLS / "swarm-arr/tests/fake_claude.py"
WEB = TOOLS / "arr-ui/web"


def built(program):
    path = TOOLS / program / "src/bin/Release/net9.0" / f"{program}{EXE}"
    if not path.exists():
        sys.exit(f"{path} isn't built: run python tools/build.py")
    return path


def environment():
    """Ours, without any variable that would point the programs somewhere other than the development set."""
    return {k: v for k, v in os.environ.items() if not k.startswith(("SWARM_ARR_", "REMEMB_ARR_", "ARR_"))} | {"ARR_DEV": "1"}


def where():
    return json.loads(subprocess.run([str(built("arr-server")), "where", "--dev"], env=environment(), capture_output=True, encoding="utf-8", check=True).stdout)


def page_url():
    settings = Path(where()["settings"])
    port = json.loads(settings.read_text(encoding="utf-8")).get("uiPort", 7755) if settings.exists() else 7755
    return f"http://localhost:{port}/"


def run(program, *args, check=True):
    done = subprocess.run([str(built(program)), *args, "--dev", "--format", "json"], env=environment(), capture_output=True, encoding="utf-8")
    if check and done.returncode:
        sys.exit(f"{program} {' '.join(args)}: {done.stderr.strip()}")
    return json.loads(done.stdout) if done.returncode == 0 and done.stdout.strip() else None


def answers(url, timeout=1):
    try:
        with urllib.request.urlopen(url, timeout=timeout):
            return True
    except OSError:
        return False


def detached(args, env, log):
    """Starts a program that outlives this script, with its output in a file."""
    flags = {"creationflags": subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP | subprocess.CREATE_NO_WINDOW} if os.name == "nt" else {"start_new_session": True}
    with open(log, "w", encoding="utf-8") as output:
        return subprocess.Popen([str(a) for a in args], env=env, stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT, **flags)


def up(real=False):
    places = where()
    home = Path(places["homes"]["arr-server"])
    home.mkdir(parents=True, exist_ok=True)
    status = run("rememb-arr", "status")
    if not status["running"]:
        env = environment()
        if not real:
            env |= {"SWARM_ARR_CLAUDE": json.dumps([sys.executable, "-B", str(FAKE_CLAUDE)]), "FAKE_CLAUDE": str(home / "fake-claude")}
        detached([built("arr-server"), "--dev", "--detached"], env, home / "arr-server.log")
        deadline = time.monotonic() + 30
        while not (status := run("rememb-arr", "status"))["running"]:
            if time.monotonic() > deadline:
                sys.exit(f"the server didn't start: see {home / 'arr-server.log'}")
            time.sleep(0.1)
        (home / "agents-are").write_text("real" if real else "fake", encoding="utf-8")
    page = page_url()
    if not answers(page + "ui.json"):
        detached([built("arr-ui"), "--dev", "--no-browser"], environment(), home / "arr-ui.log")
        deadline = time.monotonic() + 30
        while not answers(page + "ui.json"):
            if time.monotonic() > deadline:
                sys.exit(f"the page didn't start: see {home / 'arr-ui.log'}")
            time.sleep(0.1)
    agents = (home / "agents-are").read_text(encoding="utf-8") if (home / "agents-are").exists() else "real"
    print(f"server {status['url']} (agents are {agents}), page {page}")
    return page


def seed():
    """Example memories, brains, agents and mail; each only if it isn't there yet."""
    up()
    work = Path(where()["homes"]["swarm-arr"]) / "work"
    (work / "go").mkdir(parents=True, exist_ok=True)
    if not any(b["slug"] == "garden" for b in run("rememb-arr", "brains", "list")):
        run("rememb-arr", "brains", "create", "garden", "--description", "The allotment: beds, and what grows in them",
            "--structure", "bed=Name:Text:required,Sun:Text,Soil:Text",
            "--structure", "plant=Name:Text:required,Bed:Reference:bed,Planted:DateTime,Height:Number,Edible:Bool,Companions:References:plant")
        for name, sun, soil in (("North", "partial", "clay"), ("South", "full", "loam"), ("Greenhouse", "full", "compost")):
            run("rememb-arr", "records", "create", "garden", "bed", "--set", f"name={name}", "--set", f"sun={sun}", "--set", f"soil={soil}", "--by", "dev.py")
        plants = {}
        for name, bed, planted, height, edible in (
            ("Tomato", "Greenhouse", "2026-04-02", 1.4, "true"), ("Basil", "Greenhouse", "2026-04-20", 0.3, "true"),
            ("Marigold", "South", "2026-05-01", 0.25, "false"), ("Runner bean", "South", "2026-05-10", 2.2, "true"),
            ("Rhubarb", "North", "2025-03-15", 0.8, "true"), ("Foxglove", "North", "2025-06-01", 1.1, "false"),
        ):
            plants[name] = run("rememb-arr", "records", "create", "garden", "plant", "--set", f"name={name}", "--set", f"bed=@{bed}",
                               "--set", f"planted={planted}T09:00:00Z", "--set", f"height={height}", "--set", f"edible={edible}", "--by", "dev.py")["id"]
        for plant, companions in (("Tomato", "@Basil,@Marigold"), ("Runner bean", "@Marigold")):
            run("rememb-arr", "records", "update", "garden", "plant", str(plants[plant]), "--set", f"companions={companions}", "--by", "dev.py")
    configured = {b["brain"] for b in run("swarm-arr", "brains", "list")}
    for name, shared, context in (
        ("gardener", "garden", "You look after the allotment."),
        ("botanist", "garden/plant", "You know what grows well together."),
    ):
        if name not in configured:
            run("swarm-arr", "brains", "create", "--name", name, "--model", "opus", "--dir", str(work), "--shared", shared, "--context", context, "--by", "dev.py")
    if not run("swarm-arr", "agents", "list") and (Path(where()["homes"]["arr-server"]) / "agents-are").read_text(encoding="utf-8") == "fake":
        run("swarm-arr", "agents", "start", "--brain", "gardener", "--prompt", f"hello\nreport Weeding the north bed\nwait {work / 'go' / 'gardener'}", "--by", "dev.py")
        run("swarm-arr", "agents", "start", "--brain", "botanist", "--prompt", "hello\nreport Catalogued the companions", "--by", "dev.py")
        run("swarm-arr", "mail", "send", "botanist", "--to", "gardener", "--summary", "Plant basil beside the tomatoes",
            "--detail", "They keep the whitefly off. Marigolds help too.", "--by", "dev.py")
    print("seeded: memory garden; brains gardener and botanist" + ("; two fake agents" if run("swarm-arr", "agents", "list") else ""))


def shot(args):
    out = Path.home() / ".claude" / "tmp" / "arr-ui.png"
    if args and not args[0].startswith("--"):
        out = Path(args[0]).resolve()
        args = args[1:]
    out.parent.mkdir(parents=True, exist_ok=True)
    page = up()
    node = shutil.which("node") or sys.exit("shot needs Node.js")
    if not (WEB / "node_modules" / "playwright-core").exists():
        sys.exit("playwright-core isn't installed: run npm ci in tools/arr-ui/web")
    done = subprocess.run([node, str(WEB / "shot.mjs"), page, str(out), *args], cwd=WEB)
    sys.exit(done.returncode)


def down(quiet=False):
    arr_server = TOOLS / "arr-server/src/bin/Release/net9.0" / f"arr-server{EXE}"
    if not arr_server.exists():
        return
    if (run("rememb-arr", "status", check=False) or {}).get("running"):
        run("swarm-arr", "agents", "signal", "stop", check=False)
        run("rememb-arr", "stop", check=False)
    page = page_url()
    if answers(page + "ui.json"):
        # arr-ui ends by itself 10 minutes after the last request; until then, it's ended here.
        port = int(page.rsplit(":", 1)[1].strip("/"))
        for pid in listening(port):
            subprocess.run(["taskkill", "/F", "/PID", str(pid)] if os.name == "nt" else ["kill", str(pid)], capture_output=True)
    if not quiet:
        print("stopped")


def listening(port):
    """The processes listening on a port of this machine. arr-ui's is http.sys on Windows, so its own process is found by its command line."""
    if os.name == "nt":
        found = subprocess.run(["powershell", "-NoProfile", "-Command",
                                f"Get-CimInstance Win32_Process -Filter \"Name='arr-ui.exe'\" | Where-Object {{ $_.CommandLine -like '*--dev*' }} | ForEach-Object {{ $_.ProcessId }}"],
                               capture_output=True, encoding="utf-8")
        return [int(line) for line in found.stdout.split() if line.isdigit()]
    found = subprocess.run(["lsof", "-t", f"-iTCP:{port}", "-sTCP:LISTEN"], capture_output=True, encoding="utf-8")
    return [int(line) for line in found.stdout.split() if line.isdigit()]


def status():
    print(json.dumps({"server": run("rememb-arr", "status"), "page": page_url(), "pageRunning": answers(page_url() + "ui.json")}, indent=2))


def main():
    match sys.argv[1:]:
        case ["up"]:
            up()
        case ["up", "--real"]:
            down(quiet=True)
            up(real=True)
        case ["seed"]:
            seed()
        case ["shot", *rest]:
            shot(rest)
        case ["down"]:
            down()
        case ["status"]:
            status()
        case _:
            sys.exit(__doc__)


if __name__ == "__main__":
    main()
