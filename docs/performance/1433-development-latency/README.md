# Development response times (#1433)

[Q9 objective](../../architecture/10-quality-requirements.md#105-response-time-objective) · [Reference measurement](../1429-response-time-slo/README.md) · [Measuring tool](../../../scripts/MeasureDevelopment.cs)

## First window — 2026-12-30, 09:22:16–09:26:08 UTC

The external client measured the successful GitHub `development` deployment of `develop` at
`9885acf95`. One public demo login created a fresh in-memory sandbox with **341 transactions**
in the six-month window from 2026-06-30 through 2026-12-30 UTC. The development-only login
returned 404 during setup, as designed for Production or Release runtime environments.
The [public demo path](../../../code/FinanceManager.Api/Features/Identity/Controllers/LoginController.cs)
works independently of that route.

The first GET to `/alive` in the full run took **623.77 ms**. An earlier setup request at
09:17:21 UTC took 7,925.00 ms. Neither had a verified idle interval. Both are excluded from
the percentiles. After one warm-up, 20 liveness requests had **P50 134.68 ms and P95 150.55 ms**.
That baseline includes transport, hosting, middleware and the liveness handler. Subtracting
percentiles cannot isolate server time.

The table uses the slowest warm endpoint by P95 in each group in [reference run 2](../1429-response-time-slo/raw/run2-warm.txt)
(300 requests each, six months in SQLite). Values are P50 / P95 in ms. A representative endpoint
cannot establish the worst case across the deployed group.

| Group | Request | Reference | Development 1 (n=20) | Development 2 (n=20) | P95 minus reference, run 1 / run 2 (ms) |
|---|---|---:|---|---|---|
| Dashboard | Six-month overview | 7.47 / 8.82 | 139.18 / 156.48 | 152.30 / 237.33 | +147.66 / +228.51 |
| MoneyFlow | GetClosingBalance | 12.24 / 13.64 | 140.37 / 156.12 | 140.71 / 188.11 | +142.48 / +174.47 |
| Assets | GetAssetsTimeSeries | 11.39 / 13.38 | 140.29 / 246.91 | 139.54 / 144.72 | +233.53 / +131.34 |
| Analysis | GetExpenseDistribution | 8.66 / 9.79 | 136.50 / 226.57 | 137.90 / 142.68 | +216.78 / +132.89 |
| Writes | Append cash | 9.30 / 11.17 | 137.97 / 139.82 | 137.24 / 143.51 | +128.65 / +132.34 |

## Second window — 2026-12-30, 17:01:23–17:05:17 UTC

The same tool measured the same revision, `9885acf95`, again with 341 transactions in a fresh demo
sandbox. The first GET to `/alive` took **682.75 ms**, with no verified idle interval. The liveness
baseline was **P50 135.63 ms and P95 140.27 ms**.

The slow tail moved between groups. Assets and Analysis, the slowest in run 1, were within 5 ms of
the liveness P95 in run 2, while Dashboard and MoneyFlow were 97 ms and 48 ms above it. The
Dashboard median also rose by 13 ms. No group was well above the baseline in both runs, so these runs do
not show a consistently slow endpoint. They do not identify the cause of the tail.

## Repeat from the repository root

Use .NET 11 and an authenticated GitHub CLI with read access to deployment statuses and Actions logs.
Check that [CI](../../../.github/workflows/ci.yml) still maps the develop push to the development environment.
Set `FM_DEV_URL` privately to the exact App Service Application URL from that successful development job.
The short environment alias failed DNS resolution during this measurement. The script checks the job URL
and environment before contacting the site, refuses redirects and rechecks the revision at completion.

```sh
dotnet run scripts/MeasureDevelopment.cs
```

Append `-- --baseline-only` for liveness alone or `-- --test` for offline percentile checks.
For a local smoke test set the variable to the local development API's HTTP loopback origin
(numeric IPv4) and append `-- --local-smoke`. This runs one warm-up and one sample per case.

The full run waits a second
between requests and times through response buffering, excluding JSON parsing. Each case has one warm-up
and 20 samples. P50 averages the middle pair and nearest-rank P95 is the 19th sorted value.
The full run uses a fresh in-memory demo sandbox, six months ending today UTC and PLN. It counts
transactions in that window. Each cash append is followed by deletion of the returned entry, a check
for zero matches on its unique description and a check of the original count. Cleanup is outside timing.
All 21 deletions (one warm-up and 20 samples) passed both checks in each run. No request was throttled.
If a POST succeeds but its response is lost, the tool cannot confirm deletion. Discard such a run.
The tool stops on the first HTTP failure (including 429 and 5xx) without retrying login or timing errors.

## Recommendation for the maintainer

Keep Q9 unchanged. The sandbox stores the ledger in memory. The measurements cannot establish
the deployed database's query or commit latency, justify tighter SQLite server targets, or set
budgets for real accounts, concurrent users or production. Even the trivial request exceeded
every warm reference budget on this connection. With 20 samples, the second slowest request
determines P95, so a few slow responses change it a lot.

If the maintainer wants external targets for this demo scenario, the higher of the two observed P95s
plus 25%, rounded up to the next 10 ms, would give Dashboard 300, MoneyFlow 240, Assets 310,
Analysis 290 and Cash append 180 ms. These are a suggestion, not adopted targets. Take more samples first,
because the tail differed between the runs.
