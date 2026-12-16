# 001: Brains and booting

**Status: partially complete** (2026-12-12). The CLI works, and a brain has been booted and has written to its memory. What's left is under [Not done](#not-done).

Read the [README](../README.md) first for what it is and how to use it. This is the handover for whoever continues.

## What was asked for

1. A clone of hr-brain's dynamic entity types as a tool, `rememb-arr`: from the CLI, an agent creates a brain with several structures, then creates, reads, updates and deletes records in them. Swarm agents use it to keep track of whatever a project needs.
2. Scripts are Python; compiled things that agents shouldn't alter are .NET. `rememb-arr` is .NET.
3. A human triggers the build script, and agents are banned from calling it.
4. A brain can be booted with a model, which is told what structures the brain has. The proof is a brain called `poet`, booted with Haiku, that creates its own structures and writes 10 haikus to its memory.
5. A brain can be given work through its memory: a `request` with a definition of done, a checklist of `requirement` records (title, description, percent done) and a handover. The booted model carries it out, sets each requirement to 100 as it finishes, and adds a report to the handover.

## Done

| Requirement | Where | Evidence |
|---|---|---|
| Brains, structures, records, history, search | `src/` | `tests/test_rememb_arr.py`: 25 tests pass against the compiled tool |
| Human-only publishing | `publish.py`, and the rule in the root `CLAUDE.md` | Its first version, `build.py`, refused to run inside Claude Code on 2026-12-12 |
| Booting a brain | `boot.py` | `evidence/poet-1-write.txt` |
| poet creates `tag` and `haiku` (title, prose, many-to-many tags) and saves 10 haikus | the `poet` brain | `evidence/poet-structures.json`, `evidence/poet-haikus.json` |
| The memory outlives the session | a second, fresh boot | `evidence/poet-2-recall.txt` |
| poet reads a request of five bugs in its haikus and fixes them | request 26 in the `poet` brain | `evidence/poet-3-request.txt`, `evidence/poet-request.json`, `evidence/poet-requirements.json`, and the haikus before (`evidence/poet-haikus.json`) and after (`evidence/poet-haikus-after-request.json`) |

## Not done

- **Decide how strictly to enforce the publishing ban.** Today it's an instruction in `CLAUDE.md`, plus `publish.py` refusing when `CLAUDECODE` is set. Nothing stops an agent running `dotnet publish` itself. Permission deny rules in Claude Code's settings would.
- **Requests are only a convention so far.** `request` and `requirement` exist in the `poet` brain, not in new ones, and the boot task had to spell out how to work through one. A template for new brains, and a `boot.py` option that takes a request ID, would make it routine.
- **A checklist isn't strictly one-to-many.** It's a References field, so nothing stops two requests sharing a requirement. A required Reference from `requirement` to `request` would prevent that.
- **A handover is appended to by rewriting it.** The CLI has no append, so keeping the earlier text is up to the model. That hasn't been tested: poet's handover was empty.
- **Boot an existing agent on a brain.** `boot.py` starts a bare model with a one-off task. `code-arr` and `os-configure-arr` are only told about brains in the root `CLAUDE.md`; neither has used one yet.
- **`--help` doesn't explain References in JSON.** *Fixed on 2026-12-12.* Haiku first sent `"@a,@b"`, then `["a", "b"]`, before finding `["@a", "@b"]`. `boot.py` explains it in its prompt.
- **Only tested on Windows.** The code has no Windows-only parts, but macOS and Linux are untried. So is a clone whose path contains spaces, which matters for `boot.py`'s permission rules.

## Good to know

- **Values are stored by field ID, not slug.** A removed field's values stay in the file, hidden. A new field that reuses the slug starts empty.
- **The Python tests don't build.** They run whatever `build.py` last built into `src/bin/`, not `dist/`.
- **Searching reads the whole structure into memory.** That's simple, and fine for thousands of records. Move the filters into SQL if a brain outgrows it.
- **Claude's Bash resets `PATH`** from the shell profile, so adding `dist/` to it doesn't reach a booted model. `boot.py` uses the full path.
- **What a booted model can run** is the `COMMANDS` list in `boot.py`, for its own brain only. On the first attempt, when the command wasn't found, commands outside the list were denied as intended.
- **Left out of the clone:** organisations, users and roles, PII flags, plural names, screens, reports, and archive tables (deleted rows are only marked as deleted).
- **Validator codenames** (`regex`, `email`, `min`, `max`) are stored in brains: never rename or reuse one. If the tables change, raise `Format` in `tools/shared/src/Brain.cs` and add an upgrade; a brain with another format is refused.
