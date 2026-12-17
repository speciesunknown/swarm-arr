"""
Builds everything into each project's bin/ folder: the page arr-ui serves (with npm; without it, the page is left out),
then every program and the unit tests. Anyone can run this: it doesn't touch dist/, the copies agents use. Only
publish.py does that. It stops the development set first (dev.py), whose programs would keep their files in use.

    python tools/build.py
"""

import shutil
import subprocess
import sys
from pathlib import Path

TOOLS = Path(__file__).resolve().parent
WEB = TOOLS / "arr-ui" / "web"


def page():
    """Builds arr-ui/web into arr-ui/web/build, where building arr-ui picks it up."""
    npm = shutil.which("npm")
    if npm is None:
        print("build.py: no npm here, so the page isn't built; arr-ui will answer only /graphql", file=sys.stderr)
        return 0
    if not (WEB / "node_modules").exists():
        done = subprocess.run([npm, "ci"], cwd=WEB)
        if done.returncode:
            return done.returncode
    return subprocess.run([npm, "run", "build"], cwd=WEB).returncode


def main():
    sys.path.insert(0, str(TOOLS))
    import dev  # noqa: E402

    dev.down(quiet=True)
    if page():
        sys.exit("the page didn't build")
    sys.exit(subprocess.run(["dotnet", "build", str(TOOLS / "arr.sln"), "-c", "Release"]).returncode)


if __name__ == "__main__":
    main()
