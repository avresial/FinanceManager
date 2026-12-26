# Server response times: first measurement (#1429)

[Objective and its limits](../../architecture/10-quality-requirements.md#105-response-time-objective) · [How to run](../../architecture/quality/benchmarks.md#single-request-latency)

This is the evidence behind the first response-time objective, recorded on 2026-12-26.

## Setup

| | |
|---|---|
| Code | `develop` at `d937429ce`, plus the `--latency` harness mode added with this report. No production code changed. |
| Hardware | Apple M1 Max, 10 cores, 64 GB RAM, macOS 26.7.3 |
| Runtime | .NET 11.0.0 (SDK 11.0.100), Release build, workstation GC with concurrent GC off (harness setting) |
| Data | 6 months of generated demo data in SQLite, seeded 2026-12-25 and reused by every run: 337 cash entries, 7 investment trades, 6 bond entries, 184 price quotes. Seed template SHA-256 `3853fce65e2e27fd2705240c0b16d15692873f33571f06f75d944251d95073a6`; the file is not committed, and a new seed gives different rows |
| Transport | In-memory (`WebApplicationFactory`), one request at a time, rate limiter and hosted services off, offline price and currency-rate providers |

## Method

`dotnet run -c Release -- --latency` calls each benchmarked request 50 times unmeasured, then times single requests with a stopwatch: **300 per case warm, 100 per case cold**. P95 is the nearest-rank percentile of those samples.

- **Warm:** the application cache (`HybridCache`) is on.
- **Cold:** `FM_BENCH_COLD_CACHE=1` replaces `HybridCache` with a pass-through, so no request finds a stored result, and no cost of storing one is paid. Other in-process caches (such as exchange rates in `IMemoryCache`), compiled EF queries and the operating system's file cache are not cleared. This is not a process cold start.
- **Only the dashboard overview uses `HybridCache`** ([`CachingDashboardQueryService`](../../../code/FinanceManager.Application/Dashboard/CachingDashboardQueryService.cs)). Every other request runs the same code warm and cold; its two sets of columns differ only in sample count and noise.
- **Writes:** one value only. The harness removes the appended entry and drops the owner's cache after every request, so there is no separate cold case.

BenchmarkDotNet's own P95 column was not used. For reads it is taken over at most ten iteration averages (for example 26 to 32 requests each for the warm dashboard overview), not over single requests. For `Writes`, one request per iteration, it has at most ten samples. The existing BenchmarkDotNet suite is unchanged, so earlier results stay comparable.

Each run held the machine's shared test lock and lasted under two minutes. Other work used the machine between runs.

| Run | Started (local) | 1-minute load at start → end, warm | cold |
|---|---|---|---|
| 1 (not used) | 00:00 | 3.5 → 15.6 | 15.6 → 11.8 |
| 2 | 00:25 | 4.3 → 8.4 | 4.4 → 6.8 (00:40) |
| 3 | 00:52 | 3.8 → 9.8 | 4.1 → 9.2 (01:00) |
| 4, cold `Assets` and `Analysis` only | 01:05 | – | 3.9 → 4.2 |

The load at the end of a run includes the run itself and whatever else started meanwhile.

Run 1 is kept but not used: the load rose to 15.6 while it ran, and some P95 values were several times those of the later runs (investment rate, warm: 49.8 ms against 11.3 and 10.0 ms).

## P95 per request, ms

| Group | Request | Warm 2 | Warm 3 | Cold 2 | Cold 3 | Cold 4 |
|---|---|---:|---:|---:|---:|---:|
| Dashboard | `GET api/Dashboard/overview (6 months)` | 8.82 | 8.34 | 41.19 | 40.44 | – |
| Dashboard | `GET api/Dashboard/overview (1 month)` | 8.60 | 8.20 | 41.46 | 39.99 | – |
| MoneyFlow | `GET api/MoneyFlow/GetNetWorth (single date)` | 11.58 | 11.12 | 10.81 | 10.85 | – |
| MoneyFlow | `GET api/MoneyFlow/GetNetWorth (series)` | 13.17 | 13.06 | 12.76 | 11.99 | – |
| MoneyFlow | `GET api/MoneyFlow/GetInflow` | 7.60 | 7.76 | 6.74 | 7.36 | – |
| MoneyFlow | `GET api/MoneyFlow/GetOutflow` | 8.31 | 6.96 | 6.56 | 7.25 | – |
| MoneyFlow | `GET api/MoneyFlow/GetNetCashFlow` | 8.46 | 7.67 | 7.65 | 8.33 | – |
| MoneyFlow | `GET api/MoneyFlow/GetClosingBalance` | 13.64 | 13.55 | 12.98 | 11.66 | – |
| MoneyFlow | `GET api/MoneyFlow/GetLabelsValue` | 2.54 | 2.35 | 2.19 | 2.12 | – |
| MoneyFlow | `GET api/MoneyFlow/GetInvestmentRate` | 11.33 | 9.97 | 10.12 | 9.93 | – |
| Assets | `GET api/Assets/HasAssets` | 1.75 | 1.75 | 2.59 | 2.09 | 2.44 |
| Assets | `GET api/Assets/GetEndAssetsPerPosition` | 9.35 | 8.87 | 11.02 | 10.99 | 12.75 |
| Assets | `GET api/Assets/GetEndAssetsPerType` | 9.31 | 8.56 | 10.26 | 9.31 | 11.98 |
| Assets | `GET api/Assets/GetAssetsTimeSeries` | 13.38 | 11.75 | 15.54 | 15.27 | 14.80 |
| Assets | `GET api/Assets/GetInvestmentPaycheckEstimate` | 9.54 | 8.39 | 9.00 | 9.06 | 10.54 |
| Assets | `GET api/Assets/GetUnrealizedGainLossPerGroup` | 7.83 | 7.02 | 7.14 | 6.99 | 9.07 |
| Assets | `GET api/Assets/GetUnrealizedGainLossPerInstrument` | 7.93 | 7.12 | 6.79 | 7.04 | 8.53 |
| Analysis | `GET api/ExpenseDistribution/GetExpenseDistribution` | 9.79 | 9.13 | 7.84 | 9.38 | 10.80 |
| Analysis | `GET api/EssentialSpending/GetEssentialSpending` | 8.59 | 7.60 | 7.66 | 7.80 | 10.02 |
| Analysis | `GET api/Diversification (score)` | 6.73 | 6.28 | 6.58 | 6.05 | 8.82 |
| Analysis | `GET api/Diversification (breakdown)` | 8.58 | 8.22 | 9.01 | 8.66 | 12.86 |
| Analysis | `GET api/Liabilities/HasLiabilities` | 1.71 | 1.47 | 2.79 | 2.18 | 3.21 |
| Analysis | `GET api/Liabilities/GetEndLiabilitiesPerPosition` | 3.37 | 3.39 | 4.92 | 3.71 | 14.87 |
| Analysis | `GET api/Liabilities/GetEndLiabilitiesPerType` | 3.26 | 3.10 | 4.50 | 3.61 | 10.71 |
| Analysis | `GET api/Liabilities/GetLiabilitiesTimeSeries` | 2.80 | 2.64 | 4.45 | 3.56 | 4.07 |
| Writes | `POST api/transactions/cash` | 11.17 | 9.87 | – | – | – |
| Supporting | `GET api/User/Get/{userId}` | 1.29 | 1.14 | 1.00 | 0.86 | – |
| Supporting | `GET api/Currency/GetAll` | 2.00 | 1.91 | 1.91 | 1.80 | – |
| Supporting | `GET api/FinancialLabel/get-count` | 1.18 | 1.01 | 1.16 | 0.97 | – |
| Supporting | `GET api/FinancialLabel/get-by-index-and-count` | 1.33 | 1.12 | 1.26 | 1.02 | – |
| Supporting | `GET api/TransactionLog/ItemsPage/{userId} (latest)` | 11.78 | 9.48 | 10.80 | 9.39 | – |

`Supporting` is recorded for reference and has no objective.

## Noise

- Warm: the two runs differ by at most 19 % in the five groups with an objective.
- Cold, runs 2 and 3: most cases agree within 25 %. Small liability reads do not: `GetEndLiabilitiesPerPosition` 4.9 and 3.7 ms, `GetLiabilitiesTimeSeries` 4.5 and 3.6 ms, `HasLiabilities` 2.8 and 2.2 ms.
- Cold, run 4 (the repeat): in `Assets`, the slowest endpoint, which sets the target, agrees (14.8 against 15.5 and 15.3 ms), but some faster ones are up to 30 % higher than before. `Analysis` stays noisy. Several of its cases are 30–50 % higher, `GetEndLiabilitiesPerPosition` gave 14.9 ms and `GetEndLiabilitiesPerType` 10.7 ms (4.5 and 3.6 ms before). The cause was not found; with 100 samples only five lie above the P95, and `Analysis` runs first in the process, so unfinished JIT tiering is possible. The `Analysis` target rests on the highest of the three.
- A busy machine breaks the targets: in run 1 the cold six-month dashboard reached 61.5 ms (target 60) and the warm investment rate 49.8 ms (target 20).

Median, maximum and request counts are in [raw](raw/).
