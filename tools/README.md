# The tools

The swarm's programs, in C# (.NET 9), with Python scripts to build, test and publish them, and a React page.

## The programs

| Program | What it is |
|---|---|
| [`rememb-arr`](rememb-arr/) | The command line for brains: structured memory |
| [`swarm-arr`](swarm-arr/) | The command line for agents: starting, watching and signalling them, and their mail |
| `arr-server` | Does the work of both, and answers GraphQL. They start it when they need it |
| `arr-ui` | The web view: serves the page, opens it in the browser, and passes its questions on to the server |
| `arr-tray` | Windows only: an icon by the clock that watches the server. Right click for the web view, the settings, the folders, and starting, stopping or restarting the server |

The command lines only ask: everything they do is done by the server, over HTTP on this machine. Each brain's commands run one at a time, in the order they arrive. The first command starts the server in the background, and it stops after an hour without one. The tray, the web view and `rememb-arr status` show whether it's running.

```bash
arr-server status           # or rememb-arr status, or swarm-arr status: the same server
arr-server stop             # finish what's queued, then stop; agents carry on
arr-server where            # its folders, settings file and address, without starting it
arr-server                  # run it in this terminal instead, until Ctrl+C
arr-ui                      # the web view, in the browser
arr-tray                    # the icon by the clock
```

### Pointing at a server

Every program asks the server at `--server URL`, else `$ARR_SERVER`, else this machine's: `http://localhost:7744/`, or whatever port its settings give. A server on another machine works too: reach it through an SSH tunnel, say, since a server only answers requests addressed to `localhost`. A program only starts or restarts a server on this machine. Agents run where the server runs, and are told its address, so their own commands reach it.

### The development set

`--dev` on any program (or `$ARR_DEV=1`) uses a separate set of everything: brains in `~/.rememb-arr-dev` and `~/.swarm-arr-dev`, the server's folder `~/.arr-server-dev`, the server on port 7754 and the page on 7755. Nothing in it touches the real brains. `dev.py` runs it from what `build.py` built:

```bash
python tools/dev.py up              # the server and the page, with no browser; agents are played by fake_claude.py
python tools/dev.py up --real       # the same, with real Claude Code agents, which cost usage
python tools/dev.py seed            # example memories, brains, two fake agents and some mail
python tools/dev.py shot            # a headless screenshot of the page, to ~/.claude/tmp/arr-ui.png
python tools/dev.py shot out.png --click "Every memory" --click Plant
python tools/dev.py down            # stop its agents, the page and the server
```

`shot` uses [Playwright](https://playwright.dev) (`playwright-core`, in `arr-ui/web`) with the Edge or Chrome already installed, so it downloads no browser. To work on the page with hot reload, run `dev.py up`, then `npm run dev` in `arr-ui/web`: it passes its questions on to the development page.

### Settings

`settings.json` in the server's folder (`~/.arr-server`, or `$ARR_SERVER_HOME`), which the tray's *Open settings* makes and opens. Any setting left out has its default.

| Setting | Default | |
|---|---|---|
| `port` | 7744 (7754 with `--dev`) | The server's port. Restart the server after changing it |
| `uiPort` | 7745 (7755 with `--dev`) | The web view's port |
| `idleSeconds` | 3600 | How long the server waits without a command before it stops; 0 never stops. A change applies at once |

### Folders

| Folder | Holds |
|---|---|
| `~/.rememb-arr` (`$REMEMB_ARR_HOME`) | The brains, one SQLite file each |
| `~/.swarm-arr` (`$SWARM_ARR_HOME`) | swarm-arr's own store, each agent's folder, and the files agents make |
| `~/.arr-server` (`$ARR_SERVER_HOME`) | The server's settings, and its lock |

### Over HTTP

From this machine only, and only JSON, so a web page can't send it a command:

| | |
|---|---|
| `POST /api/rememb-arr`, `POST /api/swarm-arr` | Run a command: `{"args": ["brains", "list"], "actor": "me"}`. Answers `{"exit", "body"}`: the result when exit is 0, else the errors |
| `GET /api/status`, `POST /api/stop` | As the commands |
| `POST /graphql` | The agents and memories, read only. See [swarm-arr's README](swarm-arr/README.md#the-web-view) |

## Building, testing and publishing

```bash
python tools/build.py             # build everything into each project's bin/
python tools/build-and-test.py    # build, then run every test
python tools/publish.py           # humans only: update the copies agents use, in each tool's dist/
```

These need Python 3, the .NET 9 SDK and, for the page, Node.js. Without npm, `build.py` leaves the page out and `arr-ui` answers only GraphQL. Anyone can build and test at any time: the tests drive what `build.py` built, each with folders and ports of its own, never `dist/` or the real brains. `publish.py` refuses to run inside Claude Code, and while agents are busy or paused, because they use the published copies.

## Layout

| Path | |
|---|---|
| `arr.sln` | Every project |
| `shared/` | What everything is built on: brains and their storage, commands, the server and its client, places and settings |
| `rememb-arr/`, `swarm-arr/` | Each tool's commands (`lib/`), its command line (`src/`) and its tests |
| `arr-server/` | The server program, its GraphQL schema, and tests of both |
| `arr-ui/` | The web view: the program (`src/`), the page in React and TypeScript (`web/`, with `shot.mjs`), and tests |
| `arr-tray/` | The tray icon |
| `build.py`, `build-and-test.py`, `publish.py`, `dev.py` | As above |
| `testing.py` | What the tests share: the built programs, and an environment of their own for each test |
