# 003: less garbage per command

**Status: the first five optimisations are done, tested and measured** (2026-12-12). They aren't in `dist/` until a human runs `publish.py`; the copy there has only 2 and 5. Two further iterations are done too, and the user decided that's enough for now.

## Audit

This measured the build from 2026-12-12, in process, without the pipe. Records have fields A, B and C, and B holds 100 characters.

| Records in the structure | Patch A and C of one | | Get one | |
|---|---|---|---|---|
| 1 | 46 KB | 3.6 ms | 30 KB | 0.8 ms |
| 100 | 297 KB | 3.9 ms | 280 KB | 1.5 ms |
| 1,000 | 2,573 KB | 6.5 ms | 2,557 KB | 3.6 ms |
| 5,000 | 12,783 KB | 20.8 ms | 12,767 KB | 20.9 ms |

- **The SQL text is already fixed.** A record's values are one JSON column, so there is one patch statement whichever fields change. There's no statement per combination of fields to cache.
- **Preparing it isn't free, but it's small:** 1.5 KB for a new command each time, 0.5 KB for a kept one.
- **The garbage comes from labels.** Showing one record reads and parses every record in its structure (`Labels` in `Brain.Records.cs`), about 2.5 KB for each.

## Isolated SQL writer

- `Sql` in `tools/shared/src/Sql.cs` holds every statement the tool runs, except the one that sets the file format.
- `SqlWriter` runs them on one connection, and prepares each one once. It knows nothing about brains.
- `tools/shared/tests/unit` tests it on an in-memory database: ten patches of A and C must prepare one statement.
- `tests/benchmarks` measures it on its own, and whole commands too.

At the baseline, the server opened the brain again for every command, so a prepared statement lasted for one command only. Optimisation 2 changed that.

## Where JSON objects were built for nothing

- **Reading a record:** its stored JSON was parsed into objects. Then each value was turned back into JSON bytes and parsed again, to check a type that had been checked before it was stored.
- **Labels:** the same for every field of every record in the structure, to use one field.
- **Saving:** the stored JSON and the history entry were built as objects, only to be turned into text.

Optimisation 5 removed all three. Objects are still built for requests, where they're checked, and for the result. The result is also parsed and written again by the client, which costs the client a little but not the server.

## Baseline profile

BenchmarkDotNet on the build with the isolated writer and no optimisations. Full tables: `evidence/benchmarks-0-baseline.md`. Other tests were running during the first few, so compare those by garbage, not time.

| Garbage per command | 1 record | 100 records | 1,000 records |
|---|---|---|---|
| Patch A and C | 44 KB | 294 KB | 2,571 KB |
| Get one | 29 KB | 279 KB | 2,557 KB |
| List ten | 33 KB | 639 KB | 5,898 KB |

Running the patch statement alone takes 4.1 μs and 1,864 bytes when it's prepared each time, and 1.5 μs and 616 bytes when it's kept.

## Optimisations

In the order they were made. Garbage per command, with 1,000 records in the structure:

| After | Patch A and C | Get one | List ten | Full tables in `evidence/` |
|---|---|---|---|---|
| Baseline | 2,571 KB | 2,557 KB | 5,898 KB | `benchmarks-0-baseline.md` |
| 2 and 5 | 554 KB | 543 KB | 2,334 KB | `benchmarks-1-open-and-typed.md` |
| 1 | 20.7 KB | 9.9 KB | 1,801 KB | `benchmarks-2-labels.md` |
| 3 | 16.1 KB | 7.3 KB | 1,798 KB | `benchmarks-3-schema.md` |
| 4 | 14.2 KB | 7.1 KB | 1,800 KB | `benchmarks-4-read-once.md` |

Garbage is exact, but times vary with whatever else the machine is doing.

1. **Read labels only for the records shown**, and the ones they refer to. Finding a record by `@label` still reads the whole target structure.
2. **Keep the brain open between commands**, so prepared statements last. Copying or replacing the file by hand means stopping the server.
3. **Keep structures and fields in memory.** Every statement that changes them goes through `ChangeSchema` in `tools/shared/src/Brain.cs`, which forgets them; so does any command that fails.
4. **Don't read a saved record back** to show it.
5. **Read stored values straight into typed values**, without building JSON objects in between.

The memory audit and both stress tests pass on the result.

## Iterations

1. **Read only the page to show** when `records list` has no search, filter or sort. With 1,000 records, listing ten went from 1,800 KB and 1.6 ms to 36 KB and 0.19 ms. `benchmarks-5-paging.md` also starts tracking a filtered list (`FindOne`): 1,768 KB and 2.2 ms.

2. **Save to a write-ahead log, with full sync** (`Sql.UseLog`). With 1,000 records, a patch went from 1.8 ms to 0.35 ms, and reads got faster too (`benchmarks-6-log.md`). Each save is still on disk before it's confirmed. Normal sync would be faster again, but a power cut could lose the last changes. While a brain is open, recent changes are in `<brain>.db-wal`; closing it folds them into the `.db`. The stress tests pass, including killing the server 30 times.

## What's left

**Filtered, searched and sorted lists** read every record of the structure, about 1.8 KB of garbage each.

## Running the benchmarks

After running `build.py`:

```bash
dotnet tools/rememb-arr/tests/benchmarks/bin/Release/net9.0/rememb-arr.benchmarks.dll --filter "*" --artifacts <folder>
```

They run in their own process instead of letting BenchmarkDotNet build a project for each one, which is slower.
