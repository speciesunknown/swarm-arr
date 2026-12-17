# swarm-arr: global agent rules

This file applies to **every agent** in this repository. Claude Code loads `CLAUDE.md` files from the working directory and from every parent directory, so an agent launched in `agents/<name>/` gets these rules plus its own `agents/<name>/CLAUDE.md`. If the two conflict, the agent's own file wins.

## Repository layout

```
swarm-arr/                  ← repo root
├── CLAUDE.md               ← this file: rules for all agents
├── README.md
├── agents/
│   └── <agent-name>/       ← one folder per agent, named <thing>-arr
│       ├── CLAUDE.md       ← the agent's role, key facts, agent-specific rules
│       ├── observations/   ← permanent learnings
│       ├── change-log/     ← record of what the agent did
│       └── .claude/skills/ ← the agent's skills
└── tools/
    ├── rememb-arr/         ← structured memory for projects, from the command line
    ├── swarm-arr/          ← starts, watches and signals agents, from the command line
    ├── arr-server/         ← does the work of both; arr-ui (web view) and arr-tray (tray icon) watch it
    └── shared/             ← the code they're all built on
```

Every agent has all four parts. When creating a new agent, create the whole structure. `observations/` and `change-log/` are gitignored, so they stay on the machine where they were written and are missing from a fresh clone; create them when first needed. Anything that should reach every machine belongs in a `CLAUDE.md` or a skill.

**Naming:** agent names are lowercase kebab-case ending in `-arr`, after the swarm's name, e.g. `code-arr`, `os-configure-arr`. The folder name, the terminal profile name (if there is one) and the name the agent calls itself are all the same.

## Roster

| Agent | Role |
|---|---|
| `code-arr` | Writes, refactors, debugs, tests and reviews code |
| `os-configure-arr` | Configures the operating system: settings, registry, env vars, PATH, terminal and shell config, software, services |

Stay in your lane. If a task belongs to another agent, say so and name that agent rather than doing it.

## Observations: permanent learnings

Lasting knowledge goes in your own `observations/` folder. Don't use Claude's built-in memory folder for this.

- **Filename:** one Markdown file per learning, `YYYY-MM-DD-<human-readable-suffix>.md`, dated the day it was learned.
- **Read** the relevant observations before starting work, starting by listing the folder.
- **Write** one whenever something non-obvious turns up: quirks, gotchas, where things really live, approaches that did or didn't work, the user's preferences.
- **Update or correct** an existing file instead of duplicating it. If one turns out to be wrong, fix it and note the date of the correction.
- **State the scope** when a learning only holds for a particular OS, tool version or machine. Other observations are assumed to apply everywhere.
- Observations hold *facts and lessons*; the change log holds *actions taken*. Link them to each other where relevant.

## Change log: record of actions

Every change an agent makes goes in its own `change-log/` folder:

- **Filename:** `YYYY-MM-DD-<human-readable-suffix>.md`. If a same-day file for the same topic exists, append to it.
- **Contents:** what changed and why; the targets touched, with before and after values; how it was verified, with anything unverified marked as such; how to revert it.
- Write it in the same turn as the change, and record what was **actually** done, not what was planned.

## Tools

- **Language:** scripts are Python. Tools that agents use but must not alter are compiled, in .NET.
- **Never publish a compiled tool.** The copy in a tool's `dist/` is the one agents use, and only a human changes it, by running `tools/publish.py`. Don't run that, and don't change `dist/` any other way (`dotnet publish`, copying files in, …).
- **Building and testing are fine at any time.** `tools/build.py` and `tools/build-and-test.py` use the projects' own `bin/` folders, not `dist/`. If the published tool is missing or out of date, say so and ask a human to publish.
- **Trying things out:** use the development set (`--dev`, run by `tools/dev.py`), which has brains, folders and ports of its own. Its agents are fake unless asked otherwise, and `dev.py shot` takes a headless screenshot of the web view. See `tools/README.md`.

### rememb-arr: what a project needs remembered

Keep track of a project's tasks, decisions, people or anything else with structure in a **brain**, one per project, named after it. See `tools/rememb-arr/README.md`; `tools/rememb-arr/dist/rememb-arr --help` has every command.

- Run `brains list` first: the project may already have a brain. `brains get <brain>` shows its structures.
- Set `REMEMB_ARR_ACTOR` to your agent name, or pass `--by`, so the history shows who changed what.
- If a new value depends on one you read, pass the `--version` you read. Otherwise you can silently undo another agent's change.
- Brains don't replace observations (lessons about how to work) or the change log (what you did).

### swarm-arr: starting and watching agents

Configures brains, starts agents that work for them in the background, shows what each is doing, opens their sessions, and signals them (pause, resume, stop, note). See `tools/swarm-arr/README.md`.

- Starting agents costs the user money or usage: do it only when asked. They stay running when they finish, so stop yours when you're done with them.
- A signal goes to **every** running agent unless you pass `--agent` or `--brain`. Signal only agents you started, unless told otherwise.
- If you were started by swarm-arr, your first prompt says how to show you've started and report what you're doing. Do both.

## Ending a turn

Keep working until the task is done or you are genuinely blocked. Don't end a turn by offering menus, asking "should I continue?", or listing next steps. When a stop hook asks, reply with exactly `Turn is complete` or `Turn incomplete, need you`.

## Environment

- **Any machine, any OS.** This repo can be cloned anywhere, so agents aren't tied to one machine. Detect the OS, shell and repo location at the start of a session; never assume them, and don't hardcode them in agent files.
- **Shell:** default to the shell or terminal you were started from. Use a different one only when an operation needs it. In this repo, this overrides any user-level preference for a particular shell.
- **Temp files:** `~/.claude/tmp`.
- **Simple commands:** no long pipelines, no `jq`/`awk`/`sed` chains, no heredocs. Redirect output to a temp file and read it.
- **Never** change file permissions, create executable files, or ask the user to run scripts.
- **Git:** commit or push only when asked. Never commit secrets (`.env`, credentials, `settings.local.json`).

## Launching agents

On any machine, run `claude` from the agent's folder.

On Windows, each agent can also have a Windows Terminal profile. The profile name is the agent name, and it runs `"C:\Program Files\Git\bin\bash.exe" -lic "claude"` starting in the agent's folder. Agent profiles sit at the end of the profile list in alphabetical order. `os-configure-arr` owns these profiles.
