# 001: one server, a tray, a web view and thin CLIs

Asked for (2026-12-17):

- a dev version Claude can start itself and screenshot headlessly with Playwright;
- `--dev` on any of the exes uses a separate `-dev` database;
- the CLI can be pointed at any server URL with a command-line argument;
- restructure: a server exe, a tray app that watches it (right click: open UI, open settings, ...), a UI exe, CLI exes;
- one server for memories and the swarm; the idle shutdown is a setting, an hour by default; the UI exe serves the page and
  opens the browser; the CLIs keep their names, `rememb-arr` and `swarm-arr`.

## Layout

| Project | Kind | What |
|---|---|---|
| `tools/shared/src` | library `arr-shared` | brains, `App` (commands, help, client side), `Server` (HTTP), `Remote` (HTTP client), `Places`, `Settings`, `Inside` |
| `tools/rememb-arr/lib` | library `rememb-arr-lib` | rememb-arr's commands (`RemembArr.Cli`) |
| `tools/rememb-arr/src` | exe `rememb-arr` | the CLI: asks the server |
| `tools/swarm-arr/lib` | library `swarm-arr-lib` | swarm-arr's commands, agents, mail, connectors (`SwarmArr.Cli`) |
| `tools/swarm-arr/src` | exe `swarm-arr` | the CLI, plus what runs beside an agent: hook, attach, watch, mail wait |
| `tools/arr-server/src` | exe `arr-server` | hosts both command sets and GraphQL over HTTP |
| `tools/arr-ui/src` | exe `arr-ui` | serves the React page (`tools/arr-ui/web`), proxies to the server, opens the browser |
| `tools/arr-tray/src` | exe `arr-tray` (Windows) | tray icon watching the server; menu: open UI, open settings, start/stop/restart, folders, exit |

Every exe takes `--dev` and `--server URL` (the server takes `--port`). The swarm calls memories in-process (`Inside`),
not by running rememb-arr.

## Places

- Folders: `$NAME_HOME`, else `~/.NAME`, or `~/.NAME-dev` with `--dev` (or `$ARR_DEV=1`). NAME is rememb-arr, swarm-arr, arr-server.
- Server URL: `--server URL`, else `$ARR_SERVER`, else `http://localhost:PORT/` with PORT from the settings.
- Settings: `settings.json` in the server's folder: `port` (7744, dev 7754), `uiPort` (7745, dev 7755), `idleSeconds` (3600; 0 never).
- A CLI starts the server itself only for a loopback URL.

## Steps

- [x] shared: Places, Settings, Inside; HTTP Server and Remote replace the pipe; App is client-only
- [x] rememb-arr: lib + thin CLI; benchmarks use the lib
- [x] swarm-arr: lib + thin CLI; Memory and Graph use Inside; agents get ARR_SERVER and the folders
- [x] arr-server exe with GraphQL
- [x] arr-ui exe; React page moved to tools/arr-ui/web, shows the server and dev
- [x] arr-tray exe
- [x] tools/arr.sln; tools/build.py, build-and-test.py, publish.py (humans only), dev.py (up, seed, shot, down)
- [x] Playwright screenshot script (playwright-core, the installed Edge/Chrome)
- [x] tests: rememb-arr, swarm-arr updated; arr-server and arr-ui tests; all pass
- [x] READMEs and CLAUDE.md updated

## Verification

- `python tools/build-and-test.py` passes.
- `python tools/dev.py up`, `seed`, `shot` gives a screenshot of the page with the dev data; `down` stops it.
- The tray starts and shows the dev server's state (checked by running it, not by clicking).
