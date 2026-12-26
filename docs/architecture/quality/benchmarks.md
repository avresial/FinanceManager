# FinanceManager.Benchmarks

[Architecture index](../README.md) · [Owning arc42 section](../10-quality-requirements.md)

Commands in this guide run from the repository root unless an explicit `cd` is shown.

Measures the per-request cost of FinanceManager's most-used API endpoints, so an optimization refactor
has a baseline to be judged against.

The suite boots the **real API** — full middleware pipeline, JWT auth, controllers, application and
domain services, repositories, EF Core — against a **local SQLite file** seeded with the same six months
of demo data the in-app guest sandbox generates.

## Quick start

```bash
cd code/FinanceManager.Benchmarks

# 1. Check every benchmarked endpoint still returns real data (seconds, not minutes).
dotnet run -c Release -- --validate

# 2. Run the whole suite (~6 minutes).
dotnet run -c Release

# Or one group at a time.
dotnet run -c Release -- --filter '*Dashboard*'
dotnet run -c Release -- --filter '*MoneyFlow*'
```

Results land in `BenchmarkDotNet.Artifacts/results/` as GitHub-flavoured markdown (paste into a PR) and
full JSON (diff two runs programmatically).

**Always run `--validate` first.** A benchmark that quietly measures a `403` or an empty result still
produces a tidy table of numbers, which is the worst possible failure mode for a baseline. Validation
runs the same calls the suite does — discovered by reflection, so it cannot drift out of sync — and
prints the status and response size of each.

## What is covered

Read-heavy endpoints that sit on the critical path of a page load or a chart interaction, grouped by
BenchmarkDotNet category:

| Category | Endpoints | Why |
|---|---|---|
| `Dashboard` | `Dashboard/overview` over a 6-month and a 1-month window | The single most important number: what the landing page waits on after login. Two windows separate fixed overhead from cost that scales with range. |
| `MoneyFlow` | net worth (point and series), inflow, outflow, net cash flow, closing balance, labels value, investment rate | Re-fired every time a user changes the date range; felt as chart lag. |
| `Assets` | asset existence, pooled positions and asset classes, time series, paycheck estimate, pooled and per-instrument unrealized gain/loss | The heaviest reads in the app — transactions joined to listings joined to daily price quotes, then currency-converted. |
| `Analysis` | expense distribution, essential spending, diversification score and breakdown, liabilities | One per dashboard card. |
| `Supporting` | user record, currency list, label count and page, recent transaction log | Called from layout and navigation, so their cost lands on *every* interaction. |
| `Writes` | append an owner cash entry | A slow write is felt directly, and an over-broad cache invalidation makes the *next* read slow too. |

### Deliberately excluded

- **Import and export** — as requested. Bulk, user-initiated, and not on any interactive path.
- **Login** (`POST api/Login`). Its cost is dominated by password hashing, which is *supposed* to be
  slow and must not be "optimized". Including it would put a large, deliberately-fixed number next to
  numbers that are meant to move.
- **Admin, AI insight generation, label setting, price backfill, OAuth/MCP** — background or
  low-frequency work, not interactive latency.

## Reading the numbers

`Allocated` is the most portable column — allocation per request barely varies across machines and is
usually the fastest route to a real improvement. Wall time is only meaningful *relative to another run
on the same machine*.

`P95` is reported next to `Mean`, but BenchmarkDotNet takes it over at most ten iteration results (it drops upper outliers). For reads each result is an average of the requests in that iteration, so it is not the P95 of single requests; for `Writes` each is one request, but ten are too few for a P95; use the [latency mode](#single-request-latency) for that.

The `Writes` category carries wider error bars than the reads by construction. Resetting state between
invocations forces BenchmarkDotNet down to one invocation per iteration, so each measurement is a single
request rather than an average over many. Compare write numbers across runs using `Median` and `P95`, and
treat a change smaller than the error column as noise.

## Single-request latency

```bash
cd code/FinanceManager.Benchmarks
dotnet run -c Release -- --latency                          # warm
FM_BENCH_COLD_CACHE=1 dotnet run -c Release -- --latency    # cold
dotnet run -c Release -- --latency Dashboard Assets         # only these categories
```

This mode runs the same benchmark methods without BenchmarkDotNet: 50 unmeasured requests per case, then 300 (warm) or 100 (cold) requests timed one by one. It prints the median, the nearest-rank P95 and the maximum. `Writes` is skipped in the cold run, because every write already drops the owner's cache. Only the dashboard overview is stored in `HybridCache`, so the other reads run the same code warm and cold.

It is what the [response-time objective](../10-quality-requirements.md#105-response-time-objective) is checked with; the [first measurement](../../performance/1429-response-time-slo/README.md) shows the method and its noise.

## What is and is not measured

**In scope:** routing, model binding, JWT validation, authorization, the controller, application and
domain services, the repository layer, EF Core query translation and execution against SQLite, and JSON
serialization of the whole response body (every benchmark reads the response to completion, so a change
to a response DTO's shape cannot look free).

**Out of scope:** Kestrel, sockets and TLS. `WebApplicationFactory` serves requests over an in-memory
transport. This is deliberate — the excluded work is a near-constant per-request cost that a service or
query refactor will not change, and excluding it removes the largest source of run-to-run variance.
Read the numbers as *server-side work per request*, not as end-to-end wire latency.

**Also out of scope:** concurrency. Endpoints are measured one at a time, so nothing here says anything
about contention between the dashboard's parallel card requests.

### SQLite caveats

Absolute numbers do not transfer to production hardware — the point is comparing *before* against
*after* on the same machine, not capacity planning. Two provider-specific differences are worth knowing:

- **`decimal` is stored as TEXT.** SQLite has no decimal type, so EF Core stores money as text and
  aggregates coerce it to floating point. Timings are representative; the last cents of a computed
  total may not be.
- **`DateTimeOffset` is stored as an order-preserving integer.** EF Core's SQLite provider refuses to
  translate `DateTimeOffset` comparisons at all, and price quotes are filtered exactly that way. See
  `SqliteModelCustomizer`.

## Environment variables

| Variable | Default | Effect |
|---|---|---|
| `FM_BENCH_COLD_CACHE` | off | Replaces `HybridCache` with a pass-through, forcing every request down to SQLite. See below. |
| `FM_BENCH_RESEED` | off | Discards the seed template and generates a fresh dataset. |
| `FM_BENCH_SEED_MONTHS` | `6` | Months of demo history to seed. |
| `FM_BENCH_DATA_DIR` | `<bin>/benchmark-data` | Where the seed template and working copy live. |
| `FM_BENCH_LOG_LEVEL` | `Warning` | Raise to `Information` to see EF Core's SQL when diagnosing a failure. |
| `FM_BENCH_OUT_OF_PROCESS` | off | Use BenchmarkDotNet's default per-benchmark child processes instead of the in-process toolchain. |

### Warm vs cold cache — run both

```bash
dotnet run -c Release                          # warm (default)
FM_BENCH_COLD_CACHE=1 dotnet run -c Release    # cold
```

BenchmarkDotNet invokes each endpoint thousands of times, so a real cache is warm from the second
invocation onwards and the reported time collapses towards "serialize an already-computed result". That
is a legitimate number — it is what a user clicking around a warm dashboard sees — but it hides the
repository and EF Core cost that a read-path refactor actually targets.

**The gap between the two runs is the headroom.** A large gap means the cache is carrying the endpoint
and the underlying query is slow; a small gap means the cache is not helping and the cost is real work
on every request.

The following baseline numbers are retained from the original benchmark README; the original document did not record their run date or revision. They were not remeasured during the arc42 migration and must not be treated as current production performance.

The first run of this suite makes the point better than any explanation. `Dashboard/overview` over six
months, same machine, same data:

| | Mean | Allocated |
|---|---:|---:|
| Warm cache | 0.80 ms | 120 KB |
| Cold cache | 470 ms | 16.6 MB |

`HybridCache` is carrying that endpoint almost entirely. The number a user actually waits on is the cold
one — it is paid on the first dashboard load of a session, and again after every write that invalidates
the user's cached read models. Also worth noting from that first run: `Assets/IsAnyAccountWithAssets`
returns a single boolean and costs ~13 ms, the same order as endpoints that return a full breakdown.

## How the harness works

1. **`BenchmarkDatabase`** builds a pristine seeded SQLite file *once* (`seed-template.sqlite`) and
   copies it to a per-process working file for each run. The template is reused, so a baseline run and a
   post-refactor run measure byte-identical data; the copy means write benchmarks can mutate freely
   without contaminating the next run. Seeding writes to a staging file and moves it into place only on
   success, so an interrupted seed cannot leave a half-populated template behind.
2. **`BenchmarkApiHost`** boots the API against that file. It replaces the `AppDbContext` registration
   with SQLite (and asserts the swap took, so a silent fallback to the in-memory provider cannot pass
   unnoticed), removes FinanceManager's hosted services, disables rate limiting and startup backfill,
   and swaps the currency-rate and stock-price providers for offline stand-ins so no measured iteration
   can turn into an HTTP call to a rate-limited vendor.
3. **`BenchmarkEnvironment`** is a process-wide singleton holding the host, an authenticated
   `HttpClient`, and the resolved `BenchmarkScenario`.
4. **`BenchmarkScenario`** carries the seeded owner, currency and date window read from its cash entries.

Adding an endpoint: add a `[Benchmark]` method to the matching class (or a new `ApiBenchmark` subclass),
call it from `Prime()` to keep first-call costs out of the measurement, and re-run `--validate`.

## Operation-local dashboard distribution evidence

[Issue #1026 allocation comparison](../../performance/1026-assets-distribution/README.md) records the bounded warm SQLite baseline/candidate pair, exact seed/source hashes, correctness checks and limitations for sharing investment valuation within one overview or asset refresh. It establishes no browser or production latency improvement.

## Request-local bond history evidence

[Issue #1028 cold comparison](../../performance/1028-bond-history/README.md) records one sequential baseline/candidate pair on a frozen synthetic long-held-bond fixture, complete overview response parity, every daily fixture contribution, source/seed hashes and full timing/allocation artifacts. It includes the safe fixture builder and `--validate-long-bond` functional validator. Its in-process SQLite stress results do not establish typical-user, browser or production database performance.

## Applying rules on PostgreSQL

`dotnet run -c Release -- --apply-rules` is separate from the SQLite suite. It starts a disposable PostgreSQL container (Docker required) and times the whole `POST api/TransactionRules/apply` request with per-entry and with batched saves, alternating the two and checking that both leave the same rows. The [results and method](../../performance/apply-rules-batched-save/README.md) list the data sizes, the options and the limits.

## Finding subscriptions in memory

`dotnet run -c Release -- --recurring-detection` times subscription detection against the code from before #1332 on generated histories, without a database. Adding `--check` compares the results of both instead. See the [results and method](../../performance/recurring-detection/README.md).

## CSV imports on PostgreSQL

`dotnet run -c Release -- --imports` uses the same kind of disposable container. It times the cash and the investment import services with one save per day or trade and with batched saves, and checks that both give the same result and rows. See the [results and method](../../performance/csv-import-batched-save/README.md).
