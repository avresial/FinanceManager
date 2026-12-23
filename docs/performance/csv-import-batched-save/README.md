# CSV import of cash transactions and investment trades — #1340

Measured 2026-12-23 on an Apple M1 Max (10 cores, 64 GB), macOS, .NET 11.0.0 Release, PostgreSQL 17.10 in Docker Desktop with its default durable settings. Baseline: commit `882160210`.

## Result

Times cover the import service, which is the work of the background job: plan check, conflict detection, instrument matching, rules and saving. HTTP, the job queue and the alert evaluation after the import are not included and did not change. "Commands" are database round trips.

| Import | Rows | Saved | Runs | Before median (min–max) | After median (min–max) | Before memory | After memory | Before commands | After commands | Speed-up |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Cash | 30 | 27 | 15 | 43 ms (41–50) | 16 ms (15–32) | 1.3 MB | 1.1 MB | 38 | 10 | 2.7x |
| Cash | 300 | 285 | 11 | 303 ms (247–346) | 46 ms (27–73) | 10.2 MB | 7.8 MB | 282 | 10 | 6.5x |
| Cash | 3,000 | 2,865 | 5 | 2,288 ms (2,269–2,296) | 181 ms (177–185) | 99.4 MB | 73.9 MB | 2,848 | 25 | 12.6x |
| Cash | 10,000 | 9,553 | 3 | 6,110 ms (6,102–6,524) | 579 ms (565–584) | 332.5 MB | 246.1 MB | 9,541 | 67 | 10.5x |
| Investments | 5 | 4 | 15 | 31 ms (29–37) | 14 ms (13–16) | 0.9 MB | 0.6 MB | 34 | 16 | 2.2x |
| Investments | 50 | 48 | 11 | 209 ms (197–214) | 22 ms (21–22) | 7.6 MB | 1.8 MB | 261 | 23 | 9.7x |
| Investments | 300 | 288 | 5 | 1,184 ms (1,164–1,210) | 37 ms (33–38) | 80.1 MB | 7.0 MB | 1,461 | 23 | 31.7x |
| Investments | 1,000 | 960 | 3 | 4,267 ms (4,172–4,710) | 74 ms (71–76) | 608.0 MB | 21.5 MB | 4,821 | 25 | 57.4x |

"Saved" is lower than "Rows" because one day in 25 already holds a row of the file, so that day waits for review. The cash files hold 2.7 rows a day, and the trades files one trade a day over 12 instruments.

Other work ran on the machine, so read the times as approximate. The command counts are exact.

## Why it was slow, and what changed

- **Cash:** every day was saved on its own, with one query for its labels and one or two inserts. Rows are now collected over many days and saved 500 at a time.
- **Investments:** every trade read its listing, was inserted and was then read back with three more queries, although the import does not use the result. The saved trades also stayed in the EF Core change tracker, so time and memory per trade grew with the file. The listings are now read once per batch and up to 500 trades are saved together. A `listing:<id>` that many rows use is read once.

The first trade of an instrument that is not in the catalog yet still goes through the single save, because it also adds the instrument. A file may hold at most 50 searched instruments, so this does not grow with the trades.

## When a save fails

When the database refuses a batch, nothing of it is saved. The import then saves the two halves, and halves again whichever part is refused, until only the rows that cause the failure are left out.

| Failure | Before | Now |
|---|---|---|
| A cash row the database refuses | Its whole day failed. The refused rows stayed tracked, so every older day failed too: 301 of 700 rows in the test | Only that row fails |
| A trade the database refuses | That trade and every trade after it failed | Only that trade fails |
| Timeout, deadlock or connection lost during the inserts | The day or trade failed, and its rows stayed tracked for the next save | The batch is tried once more in two halves; what fails again is reported as failed |
| Failure while connecting or committing | The day or trade was reported as failed | The batch, up to 500 rows, counts as failed, and one message says that its rows may have been saved. It is not tried again. The file can be imported again: stored rows match exactly and are not added twice |
| Import cancelled | Saved days stay | Saved batches stay, and the reported progress matches them |

## Repeat it

Docker must be running. From `code/FinanceManager.Benchmarks`:

```bash
dotnet run -c Release -- --imports   # about 100 seconds
```

The command starts and removes its own PostgreSQL container, applies the real migrations and generates synthetic data from a fixed random seed.

- "Before" is the same API with `PerDaySaveRepository` and `PerTradeSaveService`, which send every day and every trade through its own production save.
- The rows and the id sequences are restored before every import, one warm-up runs per side, and the sides alternate.
- After every import the returned result (counts, errors and conflicts) and a hash of all saved rows, their ids and label links must match, or the run stops.
- As a cross-check, the untouched baseline commit ran the same harness for the sizes up to 3,000 rows and 300 trades, and sent exactly the "before" number of commands.

`CsvImportBatchTests` runs the saving, failure and cancellation scenarios on the in-memory provider, SQLite, PostgreSQL and SQL Server.
