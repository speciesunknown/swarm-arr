# swarm-arr

A small swarm of [Claude Code](https://claude.com/claude-code) agents. Each agent is just a folder: a `CLAUDE.md` that defines its role, plus folders where it builds up its own knowledge and an audit trail of what it has done.

## Agents

| Agent | What it does |
|---|---|
| [`code-arr`](code-arr/) | General software engineering: writes, refactors, debugs, tests and reviews code. |
| [`os-configure-arr`](os-configure-arr/) | Configures the operating system of whatever machine it runs on: settings, env vars, PATH, terminal and shell config. Every change is planned, confirmed, verified and logged. |

## How it works

```
swarm-arr/
├── CLAUDE.md          # global rules, loaded by every agent
├── README.md
└── <agent>/
    ├── CLAUDE.md      # the agent's role and specific rules
    ├── observations/  # permanent learnings: YYYY-MM-DD-<topic>.md
    ├── change-log/    # what the agent changed: YYYY-MM-DD-<topic>.md
    └── .claude/skills/
```

- **Layered instructions.** Claude Code loads `CLAUDE.md` from the working directory *and every parent*. An agent started in `swarm-arr/<agent>/` therefore gets the global rules plus its own.
- **Observations instead of hidden memory.** Agents write what they learn to dated, human-readable Markdown files in their own folder, where you can review and edit them.
- **Change logs.** Every action is recorded with before and after values, how it was verified, and how to revert it.
- **Local records.** `observations/` and `change-log/` are gitignored. They stay on the machine where they were written, and agents create them when needed.
- **Skills.** Repeatable procedures live in `.claude/skills/`. For example, `os-configure-arr/.claude/skills/make-os-changes` goes investigate → plan → confirm → apply → verify → log.

## Running an agent

```bash
cd swarm-arr/os-configure-arr
claude
```

On Windows, each agent can also have its own Windows Terminal profile that does the same thing.

## Adding an agent

1. Create `<thing>-arr/` with `CLAUDE.md`, `observations/`, `change-log/` and `.claude/skills/`.
2. In its `CLAUDE.md`, write the role, key facts and any rules specific to that agent. The global rules come from the root `CLAUDE.md`.
3. Add it to the roster in the root `CLAUDE.md` and to this README.
