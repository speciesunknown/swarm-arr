# 002: Server, change log and undo

**Status: step 1 (the server) is done. Steps 2 and 3 are designed only** (2026-12-12). Parts marked *decided* came from the user. The rest is a proposal.

## Why

- Changes to a brain must be linear: queued, and carried out one at a time (*decided*).
- Structure changes must be recorded, and possibly reversed (*decided*). Today only records have history, and nothing can be undone from the CLI.
- The log should tell a project's story in order. Today that means merging every record's history by hand.

## The server

*Decided:* a persistent server; changes queue up in a .NET concurrent queue; SQLite's write lock stays as reinforcement; the CLI starts the server when it isn't running; the server stops after 5 minutes without a command.

```
rememb-arr (CLI) ──named pipe──► server ──► one queue per brain ──► one writer thread per brain ──► SQLite
```

- **Same executable:** `rememb-arr serve` runs it, `rememb-arr stop` stops it, and `rememb-arr status` shows its memory use without starting it or keeping it alive. Every other command becomes a thin client with the same arguments, output and exit codes, so the existing tests still apply.
- **Queue:** a `BlockingCollection<T>` over a `ConcurrentQueue<T>` for each brain, emptied by one dedicated thread. The queue keeps arrival order; the single thread is what stops two changes overlapping. A brain's changes are linear; different brains don't hold each other up.
- **Numbering** (step 2): the writer thread gives each change the next number in its brain as it commits. That number is the order of the story.
- **Replies** are sent only after the commit, so a caller that got an answer knows the change is saved, and will see it in its next read.
- **Reads** go through the queue too. That keeps every command in one order, and a read never competes with a write for SQLite's lock.
- **Memory:** 5 seconds after the last command, the server hands unused memory back. Without that, .NET would keep it for as long as the server sits idle.
- **Connection:** a named pipe limited to the current user (`PipeOptions.CurrentUserOnly`). No port, and nothing on the network. .NET supports this on Windows, macOS and Linux.
- **Starting:** the first command starts the server if it isn't running. A lock file in the brains folder allows only one server per folder.
- **If the server dies:** waiting changes are lost, and their callers get an error. A caller may also lose the reply to a change that was saved, and gets the error `unknown-outcome`. In step 2 each request gets an ID that is stored with its change, so sending it again returns the first result instead of doing it twice.
- **Publishing:** a running server locks the `.exe` on Windows, so `publish.py` stops the one for your own brains first. A server left over from a crashed test run can block a build in the same way; end it by hand. The client and server also compare versions, so an old server is replaced after publishing.

## The change log

Every command that changes something writes one numbered **change**, with an entry for each thing it touched:

| Part | Holds |
|---|---|
| Change | number, time, actor, session, request ID, reason (`--reason`), and the change it undoes, if any |
| Entry | what (the brain, a structure or a record), its ID, its version before and after, and the values before and after |

- Structures and the brain itself are versioned and logged just as records are. They keep their own tables, because the tool needs structures before it can read records.
- Entries use field **IDs**. Today's history uses slugs, which become ambiguous when a removed field's slug is reused.
- `boot.py` sets the actor and session, and blocks `--by`. In its second write session poet passed `--by poet`, which dropped the model's name.

```
changes list <brain> [--structure S] [--by NAME] [--session ID] [--since DATE]
changes get <brain> <number>
structures history <brain> <structure>
records history <brain> <structure> <id>
```

## Undo

```
changes undo <brain> <number>
records restore <brain> <structure> <id> --version N
structures restore <brain> <structure> --version N
```

- Undoing adds a new change to the log and never erases one, so an undo can itself be undone.
- It goes through the queue like any other change.
- It's refused if a later change touched the same field, and names that change.
- The usual rules apply: nothing in use is removed, and no value may break a current validator.
- Removed fields, deleted records and deleted structures come back with their data, which is kept today but can't be reached.

## Upgrading brains

The file format goes from 1 to 2, upgraded when a brain is first opened, after copying the file. Record history carries over, with slugs turned into field IDs. Creating a structure gets its stored date, but its actor is unknown because it was never recorded.

## Order of work

1. Server, queue and thin client. **Done** 2026-12-12: built by a human, and all of these pass (output in `evidence/server-tests.txt`):
   - `tests/test_rememb_arr.py`, which `build-and-test.py` runs
   - `tests/stress_linear.py`: changes are linear, nobody is turned away, and nothing acknowledged is lost when the server is killed
   - `tests/stress_start.py`: many agents starting the server at once, or while it's stopping
   - `tests/memory_audit.py`: thousands of changes, with limits on settled memory, peak and growth. It measured 11 MB settled, 43 MB at peak and no growth over 5,000 changes, so the limits are 30, 100 and 5 MB
2. Change log, upgrade, and the commands to view it.
3. Restore and undo.

Anyone can build and test each step. A human has to run `publish.py` before agents can use it.

## Proof that changes are linear

`tests/stress_linear.py` runs many processes at once and tries to make their changes overlap. The first version, with only SQLite's lock, gave this on 2026-12-12 with 32 processes at once:

| Check | Result |
|---|---|
| 800 writes to one field | 790 saved, as one unbroken chain in an order that fits when each ran; 10 turned away |
| Control: read, add one, write back, with no version check | 128 additions gave a count of 8, so the load really does overlap |
| The same with `--version` | 128 additions gave 128; 1,039 stale writes refused and retried |
| Deleting a tag while something starts using it | 64 races, always exactly one winner |
| 64 schema changes among 64 creates | None lost |
| 60 processes killed while saving 2,000 records each | Only whole batches saved, never part of one |
| **Nobody turned away** | **Failed: 23 changes refused with "database is locked"** |

So changes were already linear, but the lock isn't a queue: waiting processes kept retrying in no particular order, and unlucky ones gave up after 15 seconds.

With the server, every check passes: all 800 writes were saved and nobody was turned away. The slowest write took 0.8 seconds, down from 15.5. The server was also killed 30 times while saving a batch: 7 batches were saved whole, 23 not at all, and nothing a caller was told had been saved was lost.
