# swarm-arr

Starts, watches and signals the swarm's agents, from the command line. Each agent works for a **brain**. swarm-arr keeps how to start the brain's agents; [rememb-arr](../rememb-arr/) keeps what the brain remembers.

## Building and publishing

It's built, tested and published with the rest of the suite: see [tools/README.md](../README.md). The command line asks [arr-server](../README.md#the-programs), which does the work of swarm-arr and rememb-arr alike; `--server URL` asks another one, and `--dev` uses the development set.

## Using it

`swarm-arr` below is `tools/swarm-arr/dist/swarm-arr`. `swarm-arr --help` lists every command and option.

```bash
# Configure a brain. If rememb-arr has no brain called poet, this makes one.
swarm-arr brains create --name poet --model haiku --dir . --context "You write haikus, and nothing else."
swarm-arr brains configure --name poet --model sonnet

swarm-arr agents start --brain poet --prompt "Write three haikus about rain, and save them"

swarm-arr watch                  # every running agent, kept up to date until Ctrl+C
arr-ui                           # the same in the browser, with their memories: http://localhost:7745/
swarm-arr agents list            # the same, once
swarm-arr agents get 2           # everything about one, including what it's waiting for
swarm-arr agents history 2       # how its state and status changed

swarm-arr agents attach --brain poet    # open its own session in this terminal

swarm-arr agents signal pause    # everyone; --brain or --agent narrows it
swarm-arr agents signal resume --message "Use British spelling from now on"
swarm-arr agents signal stop --brain poet
```

Leaving out `--name` (or `--brain` for `agents start`) shows the command's help.

### Text from files

`--context`, `--description`, `--prompt` and `--message` take the text itself, exactly as given. Add `-file` to take it from a file instead: `--context-file poet.md`, `--prompt-file task.md`. `-` means standard input. Giving both forms is refused.

### A brain from a file

```yaml
# poet.yaml
name: poet
model: haiku
dir: ../poems               # relative to this file
output: ../poems/books       # optional: where its agents put the files they make
shared: [poems, post/letter]  # optional: other memories its agents use too, or single structures in them
description: Haikus          # kept in rememb-arr
context-file: poet.md        # or the text itself, as context: You write haikus
```

```bash
swarm-arr brains create --file poet.yaml
swarm-arr brains configure --file poet.yaml    # after changing poet.yaml or poet.md
```

- The files are read when you run the command, not when an agent starts. After a change, run `configure` again.
- `configure` changes only the keys in the file. A key that's there but empty clears its value.
- Options on the command line win over the file, so `--name` with a shared file makes several similar brains.

Output formats, errors and exit codes are the same as rememb-arr's. The settings are the same too, but start with `SWARM_ARR_`.

## How an agent starts

1. `agents start` starts a session of the brain's program in the background (for Claude Code, `claude --bg`) and returns at once.
2. The agent is told its context, what its memory holds, how to use rememb-arr and how to keep in touch. Its first prompt is its task, with a passphrase: a new GUID each time.
3. The agent echoes the passphrase with `agents hello`. Only then does its state go from `starting` to `working`.
4. While it works, it sends short statuses with `agents report`.
5. When it finishes, it's `idle`: still running, and ready for more. It stays until you stop it.

| State | Meaning |
|---|---|
| `starting` | Running, but hasn't echoed its passphrase |
| `working` | Busy |
| `waiting` | Needs you, usually to allow something. Attach to answer; `agents get` says what it's waiting for |
| `idle` | Finished what it was asked |
| `silent` | Finished without echoing its passphrase, so don't trust that it understood |
| `pausing`, `paused` | Told to pause; holding |
| `stopped`, `ended`, `failed` | Stopped by a signal; ended some other way; couldn't be started |

Agents don't depend on the server: it can stop and start while they work.

## Brains that work together

Agents of different brains work together through a memory they share. List it under `shared` (or `--shared "one two"`) in each brain; it's a brain in rememb-arr like any other, and it's made if it's missing. Each agent is told what it holds and may use it as it uses its own.

To share only part of a memory, list `memory/structure`: `post/letter` gives an agent the records of `letter` in `post`, and nothing else there. It can read that structure's fields but not change them, and the structure must exist before the agent starts. This works for another brain's own memory too, such as `poet/haiku`.

Sharing decides what an agent is told about and may use unasked. It isn't a lock: an agent whose folder lets it run any command could still read the rest.

Nothing tells an agent when a shared memory changes: it has to look. Agree in the briefs who writes what, and how they leave messages for each other.

## Mail between brains

Every configured brain has an inbox. Mail goes from one brain to another and begins a thread between the two, in which either may reply. Each message has a one-line `--summary`, which is all an inbox shows, and an optional `--detail` (or `--detail-file`), which only reading the thread shows.

```bash
swarm-arr mail send critic --to poet --summary "Rain is overdone" --detail-file notes.md
swarm-arr mail inbox poet              # threads with mail poet hasn't read; --all for every one
swarm-arr mail read poet 12            # the whole thread; poet's mail in it is then read (--peek leaves it unread)
swarm-arr mail reply poet 12 --summary "Fair: I'll swap two"
swarm-arr mail wait poet --timeout 300 # waits until poet has unread mail, then shows its inbox
```

The brain named first is the one acting: the sender, or whose inbox it is. Anyone may read any inbox; agents are only allowed to use their own brain's.

A running agent is told of new mail for its brain at its next step, or when it would finish, which keeps it going. Mail sent before it started is announced when it starts. An idle agent isn't told until someone types to it, so agents that expect an answer are told to run `mail wait`, which waits without costing anything, rather than sleeping and checking.

Mail is kept in swarm-arr's own store, not in rememb-arr: for working together on shared records, use a shared memory instead.

## Where an agent's files go

Files an agent is asked to make go in its brain's output folder: `~/.swarm-arr/output/<brain>/` unless the brain sets `output` (or `--output`). The folder is made when an agent starts. The agent is told to use it unless the task says where, and may write there without asking.

Editing a project's own files is different. In a git repository, Claude Code makes a background session work in a worktree under `.claude/worktrees/`, so its changes are there, not in your checkout. The default output folder is outside any repository, so that doesn't affect it.

## Joining a running agent

`swarm-arr agents attach --brain poet` opens the agent's own session in your terminal, with everything it has said and done. You can type to it, interrupt it, or answer what it's asking. If the brain has several running agents, choose one with `--agent`.

In Claude Code, Ctrl+Z leaves the session and it carries on. `/exit` may end it.

## Signals

| Signal | Effect |
|---|---|
| `pause` | Holds the agent at its next tool call. It's `pausing` until it gets there, then `paused`. It can't interrupt a model that's thinking, or a command that's already running |
| `resume` | Lets it carry on |
| `stop` | Ends it at once, with everything it started |
| `note` | Only passes on `--message`, which `pause` and `resume` can carry too |

An agent gets its messages at its next tool call, or when it's about to finish. One that's already idle gets them with the next thing you type to it.

## The web view

`arr-ui` (or *Open UI* in the tray) serves a page at http://localhost:7745/ and opens it in the browser. It passes the page's questions on to the server, and ends 10 minutes after the page is closed. It only reads: nothing on it changes an agent or a memory, and only this machine can reach it.

- **Agents:** the running ones down the side, updated every 2 seconds: state, status, how long each has been up and how long it's been quiet. Tick *finished ones too* for the rest.
- **Grids:** choose an agent and each structure of its memories gets a tab, its own and those it shares, as far as it may use them. *Every memory* shows them all. Each grid is made from the structure's fields: search any text, filter with `where` (`points[gte]=2; done=true`), sort by a column, page through. It refreshes every 5 seconds.
- **The graph:** a reference is a chip. Click it, or a row, to open that record, with every field in full and the records that refer to it. Follow those from there; the trail at the top leads back.
- **GraphQL:** the page reads everything through the server's GraphQL at `/graphql` (http://localhost:7744/graphql), and the *GraphQL* tab lets you write your own queries. The schema is made from the memories as they are, and remade every few seconds:

```graphql
{
  agents(all: true) { agent brain state status shared memories { name structures { slug records } } }
  memories { name structures { slug type fields { slug field type target } } }
  commission {                                  # each memory is a field; each structure, a field of that
    limerick(q: "cat", where: ["translated=true"], sort: "-updated", take: 10) {
      total
      records { id title english translated updatedBy }
    }
  }
  post { letter { records { subject from { name } copiedTo { name } } } }   # references are links to records
}
```

GraphQL names are the slugs in camelCase (`copied-to` is `copiedTo`), and types are `Memory_Structure`. Anything that isn't a letter or digit becomes `_`. `sort` and `where` use the slugs, as rememb-arr does. To work on the page itself, see [the development set](../README.md#the-development-set).

## What an agent may do

It can always greet, report, and use its own brain, apart from deleting it. For everything else, the settings of the folder it starts in apply. If those ask for permission, the agent is `waiting` until you attach and answer. These are permissions, not a sandbox.

## Connectors

A connector is everything that depends on which program plays the agent. Claude Code is the only one so far. To add another, implement `IConnector` in `lib/Connectors.cs` (start a session, say what each is doing, stop one, open one in a terminal, pass on a message) and list it in `Connectors.Known`. A brain chooses one with `--connector`. The program must be able to run shell commands, to run a hook before each one (that's how pausing works), and to keep sessions in the background that you can join.

The Claude connector runs `claude` from the PATH, or `$SWARM_ARR_CLAUDE`, with your sign-in, so agents count towards your usage. Claude Code only starts background sessions in folders you've trusted: run `claude` once in a new folder first. The sessions are ordinary ones, so `claude agents` lists them too.

## The server

It's arr-server, which rememb-arr uses too: the first command starts it in the background, each brain's commands run one at a time, and it stops after an hour without one. `swarm-arr status` and `swarm-arr stop` work as rememb-arr's do; stopping it doesn't stop agents. Everything is kept in `~/.swarm-arr` (or `$SWARM_ARR_HOME`). Conversations aren't: Claude Code keeps those.

Agents run where the server runs, and are told its address (`$ARR_SERVER`) and folders, so their commands reach the same server, and start it again if it has stopped. `agents attach` opens a session on this machine, so it needs the server to be here too.

## Layout

| Path | Purpose |
|---|---|
| `lib/Cli.cs` | The commands, their options and help |
| `lib/Store.cs` | What's kept, and the `brains` commands |
| `lib/BrainFile.cs` | Reads a brain's settings from YAML |
| `lib/Agents.cs` | The `agents` commands |
| `lib/Briefing.cs` | What an agent is told when it starts, and may do unasked |
| `lib/Mail.cs` | The `mail` commands |
| `lib/Connectors.cs`, `lib/ClaudeConnector.cs` | The programs that can be agents |
| `lib/Memory.cs` | Asks rememb-arr, in the same server |
| `src/` | The command line, and what isn't done by the server: the hook, attaching, `watch` and `mail wait` |
| `tests/` | Drives what `build.py` built, with `fake_claude.py` in place of Claude Code |
| `../arr-server/` | The server that runs these commands, and its GraphQL schema |
| `../arr-ui/` | The web view |
