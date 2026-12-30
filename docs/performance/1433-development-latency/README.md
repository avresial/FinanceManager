# Development response times (#1433, draft)

[Q9 objective](../../architecture/10-quality-requirements.md#105-response-time-objective) · [Reference measurement](../1429-response-time-slo/README.md) · [Measuring tool](../../../scripts/MeasureDevelopment.cs)

## First window — 2026-12-30, 09:17–09:18 UTC

The successful GitHub `development` deployment of `develop` at `9885acf95` served the liveness probe.
The first external GET to `/alive` at 09:17:21 UTC took **7,925.00 ms**. Prior traffic was unknown,
so this cannot establish a post-idle time. The documented development demo login returned HTTP 404.
[Deployment guidance](../../architecture/operations/deployment.md) allows a runtime environment that
disables this route even on the development site. The response alone does not establish the setting.
No session was obtained, no financial data was read or written, and data size is unknown.

A separate baseline-only run started at 09:17:51 UTC on the same revision. Its first request took
635.40 ms. After one more warm-up, 20 sequential requests had **P50 136.34 ms and P95 140.36 ms**.
This includes transport, hosting, middleware and the liveness handler. It cannot isolate server time
or be subtracted from another endpoint's P95 to estimate its server P95.

The table uses the slowest warm endpoint by P95 in each group in [reference run 2](../1429-response-time-slo/raw/run2-warm.txt)
(300 requests each, six months in SQLite). Values are P50 / P95 in ms. A representative endpoint
cannot establish the worst case across the deployed group.

| Group | Request | Reference | Development 1 (n=0) | Development 2 | P95 difference |
|---|---|---:|---|---|---|
| Dashboard | Six-month overview | 7.47 / 8.82 | Blocked | Pending | Unknown |
| MoneyFlow | GetClosingBalance | 12.24 / 13.64 | Blocked | Pending | Unknown |
| Assets | GetAssetsTimeSeries | 11.39 / 13.38 | Blocked | Pending | Unknown |
| Analysis | GetExpenseDistribution | 8.66 / 9.79 | Blocked | Pending | Unknown |
| Writes | Append cash | 9.30 / 11.17 | Blocked | Pending | Unknown |

## Second window — pending

Complete the first authenticated run when documented demo access is available. Repeat at a different
time of day. Record both UTC windows, revisions, transaction counts, baseline, first request and any
independently verified idle interval. Fill in the table and subtract reference P95 from each deployed P95.

## Repeat from the repository root

Use .NET 11 and an authenticated GitHub CLI with read access to deployment statuses and Actions logs.
Check that [CI](../../../.github/workflows/ci.yml) still maps the develop push to the development environment.
Set `FM_DEV_URL` privately to the exact App Service Application URL from that successful development job.
The short environment alias failed DNS resolution during this measurement. The script checks the job URL
and environment before contacting the site, refuses redirects and rechecks the revision at completion.

```sh
dotnet run scripts/MeasureDevelopment.cs
```

Append ` -- --baseline-only` for liveness alone or ` -- --test` for offline percentile checks.
Stop on any HTTP failure, including 429 or 5xx. Never substitute another login. The tool waits a second
between requests and times through response buffering, excluding JSON parsing. Each case has one warm-up
and 20 samples. P50 averages the middle pair and nearest-rank P95 is the 19th sorted value.
The full run uses a fresh in-memory demo sandbox, six months ending today UTC and PLN. It counts
transactions in that window. Each cash append is followed by deletion of the returned entry, a check
for zero matches on its unique description and a check of the original count. Cleanup is outside timing.
These authenticated steps remain unverified on the deployment.

## Recommendation for the maintainer

Keep Q9 unchanged. Even the trivial request exceeded every warm reference budget on this connection.
After two complete runs, consider separate external P95 targets per measured route using the higher
of the two observed P95s plus 25%, rounded up to 10 ms. Review baseline variation and repeat noisy cases
before adopting numbers. These samples cannot establish production performance or database latency.
