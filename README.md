# swarm-arr

A swarm of [Claude Code](https://claude.com/claude-code) agents, and the tools that let them work together without you watching.

- **Agents** are folders. Each has a `CLAUDE.md` with its role, and builds up its own notes and an audit trail as it works.
- **Brains** are structured memories, kept by [`rememb-arr`](tools/rememb-arr/): tasks, decisions, poems, whatever a project needs, as records you can query from the command line.
- **[`swarm-arr`](tools/swarm-arr/)** starts agents in the background to work for a brain, shows what each one is doing, signals them, and lets brains share memory and send each other mail.

## What it looks like

Two brains, a writer and a translator, share one memory and talk by mail. A third brain, a customer who keeps changing her mind, sends them orders:

```bash
swarm-arr brains create --file brains/limericist/limericist.yaml
swarm-arr brains create --file brains/latinist/latinist.yaml
swarm-arr brains create --file brains/karen/karen.yaml

swarm-arr mail send karen --to limericist --summary "ORDER: 4 limericks about cats" --detail "In Latin too, please."
swarm-arr agents start --brain limericist --prompt "Read your inbox and do what karen asks."
swarm-arr agents start --brain latinist   --prompt "Read your inbox and do what karen asks."

swarm-arr agents list            # what each agent is doing, in its own words
swarm-arr mail inbox karen       # their replies
swarm-arr mail send karen --to limericist --summary "Actually, dogs. Five of them."
```

The writer saves each limerick in the shared memory, and the translator picks it up from there. When an order changes the English, the writer resets the translation and mails the translator what changed. When two orders contradict each other, the later one wins and the agents pass that on to each other. When they're done, they wait for more mail rather than stopping, until the customer says the job is finished.

## Layout

```
swarm-arr/
├── CLAUDE.md              # rules every agent follows
├── agents/                # interactive agents you run yourself
│   └── <name>-arr/
│       ├── CLAUDE.md      # its role and rules
│       ├── observations/  # what it has learned (kept local)
│       ├── change-log/    # what it has changed (kept local)
│       └── .claude/skills/
├── brains/                # brain files for swarm-arr: model, folder, shared memory, briefing
│   └── <brain>/<brain>.yaml + <brain>.md
└── tools/
    ├── rememb-arr/        # structured memory from the command line
    ├── swarm-arr/         # starts, watches, signals and connects agents
    ├── arr-server/        # does the work of both, and answers GraphQL
    ├── arr-ui/            # the web view
    ├── arr-tray/          # the tray icon that watches the server (Windows)
    └── shared/            # the .NET code they're all built on
```

## The agents

| Agent | What it does |
|---|---|
| [`code-arr`](agents/code-arr/) | Writes, refactors, debugs, tests and reviews code. |
| [`os-configure-arr`](agents/os-configure-arr/) | Configures the operating system it runs on: settings, environment variables, PATH, terminal and shell. Every change is planned, confirmed, verified and logged. |

Run one from its folder:

```bash
cd agents/os-configure-arr
claude
```

Claude Code loads `CLAUDE.md` from the working directory and every parent, so each agent gets the global rules and its own. On Windows, an agent can also have a Windows Terminal profile of the same name.

## The tools

### rememb-arr: memory

A **brain** holds **structures**, and structures hold **records**. Fields are typed, and records can reference each other. Every change is kept in a history, with who made it. Writers pass the version they read, so one agent can't silently undo another's change.

```bash
rememb-arr brains create my-project --structure "task=Title:Text:required,Points:Int:min=1"
rememb-arr records create my-project task --set title="Write the docs" --set points=2
rememb-arr records list my-project task --where "points[gte]=2" --sort -updated
```

See [its README](tools/rememb-arr/README.md).

### swarm-arr: agents

- **Brains:** each has a model, a folder, a briefing, and other memories it may use. A brain can use a whole memory, or only one structure of it.
- **Agents:** started in the background, one per run. Each says hello with a passphrase it was given and reports its status as it works. You can list them, watch them, attach to their sessions, and pause, resume, stop or send a note to them.
- **Mail:** every brain has an inbox of threads. A message has a one-line summary and an optional detail. Running agents are told about new mail at their next step, and can wait for it.
- **Web view:** `arr-ui` (or *Open UI* in the tray) shows the running agents in the browser, with a grid made from each structure of their memories. You can search the grids, sort and filter them, and follow references from record to record. Everything is read through a GraphQL endpoint made from the memories as they are, which you can query yourself. It's local and read-only.
- **Permissions:** an agent may run only the commands for its own brain, the memory it shares and its own mail.

See [its README](tools/swarm-arr/README.md).

### The server, the tray and the development set

Both command lines only ask: [`arr-server`](tools/README.md) does the work, over HTTP on this machine. It starts when a command needs it and stops after an hour without one. `--server URL` points any program at another server. `--dev` uses a separate development set of brains, folders and ports, which `python tools/dev.py` starts, fills with examples and screenshots headlessly. See [the tools' README](tools/README.md).

## Building

Everything is .NET 9, with tests in Python and a page in React:

```bash
python tools/build-and-test.py
```

Builds go to each project's `bin/`. Agents use the copies in `dist/`, and only a human updates those, with `python tools/publish.py`. `dist/` isn't in git, so publish after cloning.

## Adding an agent

1. Create `agents/<thing>-arr/` with a `CLAUDE.md` and `.claude/skills/`. Its `observations/` and `change-log/` folders are made when first needed.
2. In its `CLAUDE.md`, write its role, key facts and any rules of its own.
3. Add it to the roster in the root `CLAUDE.md` and to this README.

## Adding a brain

Write `brains/<name>/<name>.yaml` (name, model, dir, shared, description, context-file) and the briefing it names, then:

```bash
swarm-arr brains create --file brains/<name>/<name>.yaml
```

After changing either file, run `swarm-arr brains configure --file brains/<name>/<name>.yaml`.
