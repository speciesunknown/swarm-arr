# rememb-arr

Structured memory for agents, from the command line. A **brain** holds **structures** (such as `task` or `note`), each defined at runtime by typed fields. A structure holds **records**. It's hr-brain's schema-driven core, without the server, sign-in or UI.

## Building and publishing

```bash
python tools/rememb-arr/build.py             # build
python tools/rememb-arr/build-and-test.py    # build, then test
python tools/rememb-arr/publish.py           # humans only: update the copy agents use
```

These need Python 3 and the .NET 9 SDK. Anyone can build and test at any time. Publishing replaces `dist/rememb-arr` (`.exe` on Windows), which is the copy agents use, so agents must not do it. `publish.py` refuses to run inside Claude Code; use your own terminal.

## Using it

`rememb-arr` below is `tools/rememb-arr/dist/rememb-arr`. `rememb-arr --help` lists every command and option; `rememb-arr records --help` narrows it down.

```bash
# A brain with two structures. A note points at one task and any number of tags.
rememb-arr brains create my-project \
  --structure "task=Title:Text:required,Points:Int:min=1:max=5,Done:Bool" \
  --structure "note=Body:Text:required,About:Reference:task,Tags:References:tag" \
  --structure "tag=Name:Text:required"

rememb-arr records create my-project task --set title="Write the docs" --set points=2
rememb-arr records create my-project note --set body="Nearly there" --set about="@Write the docs"
rememb-arr records update my-project task 1 --set done=true --version 1
rememb-arr records list my-project task --where "points[gte]=2" --where done=true --sort -updated
rememb-arr records history my-project task 1
rememb-arr records delete my-project note 2

rememb-arr structures patch my-project task --add-field "Due:DateTime" --remove-field points
```

- **Output** is YAML on standard output. For another format, add `--format json` or `--format tsv` to any command, or set `$REMEMB_ARR_FORMAT`. Scripts should ask for JSON. TSV is the shortest, but shows only each record's ID, version and values.
- **Input** can be YAML wherever `--json` works: use `--yaml`. `records create` also takes `--tsv`: a header line of field slugs, then a line for each record. All of them can be inline, `@file`, or `-` for standard input.
- **Problems** are always JSON: `{"errors": [{path, message, field?, rule?}]}` on standard error. The exit code is 0 for done, 1 for refused and 2 for wrong usage.
- **Field types:** Text, Int, Number, Bool, DateTime, Guid, Reference (one record) and References (a list of records).
- **Validators:** `regex`, `email`, `min` and `max`.
- **Choosing records:** by ID, or by `@label`, where the label is the value of the structure's display field. In JSON, a References value is a list: `["@one", "@two"]`.
- **Several at once:** `records create … --json '[{…}, {…}]'` creates all of them or none.
- **History:** every change is kept, with who made it (`--by`, or `$REMEMB_ARR_ACTOR`).
- **In use:** a record or structure that another one refers to can't be deleted.

## The server

The first command starts a server in the background, and every command goes through it. Each brain has one queue, so its commands run one at a time, in the order they arrive. The server stops after 5 minutes without a command; the next command starts it again.

```bash
rememb-arr status    # is it running, and how much memory does it use?
rememb-arr stop      # finish what's queued, then stop
```

A queue doesn't stop one writer from undoing another's work. If a new value depends on the one you read, pass the `--version` you read; the change is refused if someone got there first.

## Where brains live

Each brain is one SQLite file in `~/.rememb-arr`, or in `$REMEMB_ARR_HOME`. They stay on the machine and aren't in this repository. The server keeps a brain's file open once it's been used, so run `rememb-arr stop` before copying or replacing one by hand. Until it closes, recent changes are in a second file, `<brain>.db-wal`. Deleting a brain moves its file to `deleted/` there; move it back to restore it.

## Booting a brain

```bash
python tools/rememb-arr/boot.py poet "Write a haiku about rain" --model haiku
```

This starts a model that can only run `rememb-arr`, and only on that brain. It's told what the brain holds and how the CLI works, then given the task. The brain has to exist first. It uses your Claude Code sign-in, so it counts towards your usage.

## Layout

| Path | Purpose |
|---|---|
| `src/` | The commands (C#, .NET 9) |
| `../shared/src/` | The server, command line and storage, shared with [swarm-arr](../swarm-arr/) |
| `tests/test_rememb_arr.py` | The ordinary tests, which `build-and-test.py` runs. Like all the Python tests, they drive what `build.py` last built, not `dist/` |
| `../shared/tests/unit/` | C# unit tests of the SQL writer, stored values and formats, each on its own. `build.py` compiles them and `build-and-test.py` runs them |
| `tests/benchmarks/` | BenchmarkDotNet: time and garbage per command. See [003](features/003-less-garbage.md) |
| `tests/stress_linear.py` | Brute force: do changes ever overlap or get lost? Takes minutes |
| `tests/stress_start.py` | Many agents starting the server at once, or while it's stopping |
| `tests/memory_audit.py` | Thousands of changes, measuring the server's memory |
| `build.py` | Builds the tool, its benchmarks and the shared unit tests |
| `build-and-test.py` | The same, then runs the unit tests and the ordinary tests |
| `publish.py` | Updates `dist/`. Humans only |
| `boot.py` | Boots a brain with a model |
| `features/` | What's done, what isn't, and evidence |
