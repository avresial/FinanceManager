# Applying transaction rules to existing history — #1328

Measured 2026-12-23 on an Apple M1 Max (10 cores, 64 GB), macOS 26.7.3, .NET 11.0.0 Release, PostgreSQL 17.10 in Docker Desktop with its default durable settings. Baseline: commit `60cfeb629`.

## Result

**Apply to existing transactions** on the Transaction rules page (`POST api/TransactionRules/apply`) goes through the owner's whole cash history while the user waits. Times cover the whole request: HTTP pipeline, authentication, rules, database and alert evaluation. "Commands" are database round trips.

| Entries | Changed | Runs | Before, median (min–max) | After, median (min–max) | Memory before → after | Commands before → after | Speed-up |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 250 | 113 | 15 | 418 ms (275–496) | 50 ms (31–73) | 18.7 → 5.3 MB | 356 → 23 | 8.4x |
| 500 | 230 | 15 | 464 ms (451–529) | 43 ms (42–51) | 51.3 → 9.9 MB | 710 → 29 | 10.7x |
| **3,000 (typical)** | 1,443 | 9 | 3,924 ms (3,873–4,057) | 202 ms (197–210) | 1,366 → 56.6 MB | 4,386 → 102 | **19.4x** |
| 10,000 | 5,000 | 5 | 23,407 ms (23,269–30,980) | 814 ms (742–833) | 15,451 → 191 MB | 15,162 → 312 | 28.8x |

With about half of the entries changed, the gain reaches 10x at roughly 500 entries.

3,000 entries is about three years at 2.7 card payments and transfers a day. 10,000 is the record limit of the Basic plan.

### It depends on how many entries the rules change

Only the saving got faster. At 3,000 entries (these rows ran while the machine was busy, so read them as approximate):

| Changed entries | Before, median | After, median | Commands before → after | Speed-up |
|---:|---:|---:|---:|---:|
| 0 | 85 ms | 85 ms | 48 → 48 | 1.0x |
| 134 (4%) | 499–575 ms | 120–123 ms | 458 → 101 | 4–5x |
| 684 (23%) | 1.9–2.3 s | 153–159 ms | 2,108 → 101 | 12–15x |
| 3,000 (100%) | 19–25 s | 388–724 ms | 9,057 → 102 | 34–49x |

So the first pass over an imported history gains the most, and repeating it after adding one narrow rule gains about 4x.

## Why it was slow, and what changed

Every changed entry was saved on its own: read the entry, read its labels, save. That is three round trips per entry. The saved entries also stayed in the EF Core change tracker, and each save scans everything tracked, so the time and memory per entry grew with the history.

The service now hands the changed entries of each 200-entry page to a batched `UpdateByOwner`, which reads them and their labels in two queries, saves them together and clears the tracker.

A page is now saved completely or not at all. If a request fails midway, the pages before it stay saved, where previously the individual entries before it did. An entry the owner deletes during the save does not fail its page: the page is read and saved once more without it.

## Repeat it

Docker must be running. From `code/FinanceManager.Benchmarks`:

```bash
dotnet run -c Release -- --apply-rules                 # the first table, about 5 minutes
dotnet run -c Release -- --apply-rules --entries 500   # one size
dotnet run -c Release -- --apply-rules --shares        # the second table
```

The command starts and removes its own PostgreSQL container, applies the real migrations and generates synthetic data from a fixed random seed. It needs no new package.

- "Before" is the same API with `PerEntryUpdateRepository`, which calls the unchanged single-entry save for every entry.
- The rows are restored before every request, one warm-up runs per side, and the sides alternate.
- After every request a hash of all entries, label links and alert states must match, or the run stops.
- As a cross-check, the untouched baseline commit ran the same harness. It sent the same number of commands (710 and 4,386), allocated the same memory (52.5 MB and 1,407 MB) and took a similar time.

`ApplyTransactionRulesBatchTests` compares the rows left by both ways of saving for empty, single-entry, page-boundary and multi-page histories, and the alert states. It also checks that a page that fails to save changes nothing while earlier pages stay, and that an entry deleted during the save is skipped. [raw-output.txt](raw-output.txt) holds the unedited tables, including the noisy ones.

## Limits

One user at a time, with the API and database on one machine. A remote database makes each round trip slower, which should widen the gap, but that was not measured. The 50% share of changed entries is an assumption, not a figure from real users.
