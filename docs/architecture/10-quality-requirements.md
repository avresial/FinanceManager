# 10. Quality requirements

[Architecture index](README.md)

FinanceManager's quality priorities are financial correctness, isolation/security, reliable interaction, maintainable boundaries and practical performance. This section turns those goals into assessable scenarios. **Required** means the expected behavior follows existing architecture/security/financial contracts; it does not mean every case has passed. **Proposed** means a target/workload needs agreement and measurement. Test source demonstrates coverage intent, not a successful run or a production guarantee.

## 10.1 Quality tree

This tree groups the documented quality scenarios; priorities are the architecture baseline's proposed ordering, not evidence of stakeholder approval or measured compliance.

```mermaid
mindmap
  root((Quality))
    Integrity & security
      Q1 Owner isolation
      Q2 Financial semantics
      Q3 Safe startup & OAuth
    Reliability & consistency
      Q4 Recoverable snapshots
      Q5 Write / cache consistency
      Q6 Dependency outcomes
      Q7 Partial-import integrity
    Maintainability
      Q8 Enforced boundaries
    Performance & usability
      Q9 Responsive reads
      Q10 Accessibility
    Operability
      Q11 Health & recovery
      Q12 Diagnosability
```

| Quality attribute | Refinement / scenario leaves |
| --- | --- |
| Integrity and security | Owner isolation (Q1), financial semantics (Q2), safe startup and OAuth validation (Q3) |
| Reliability and consistency | Recoverable snapshots (Q4), write/cache consistency (Q5), external dependency outcomes (Q6), partial-import integrity (Q7) |
| Maintainability | Enforced project boundaries and reviewable feature changes (Q8) |
| Performance and usability | Representative read workloads (Q9), keyboard/assistive-technology access (Q10) |
| Operability | Health/recovery behavior (Q11), actionable and safe diagnostics (Q12) |

## 10.2 Quality scenarios

```mermaid
quadrantChart
    title Scenario priority vs. evidence strength
    x-axis Weak evidence --> Strong automated evidence
    y-axis Medium priority --> Highest priority
    quadrant-1 Guarded
    quadrant-2 Gap - priority work
    quadrant-3 Watch
    quadrant-4 Covered, lower stakes
    Q1 Isolation: [0.62, 0.95]
    Q2 Financial: [0.75, 0.92]
    Q3 Safe startup: [0.6, 0.88]
    Q4 Snapshots: [0.8, 0.68]
    Q5 Cache consistency: [0.66, 0.64]
    Q6 Dependencies: [0.7, 0.6]
    Q7 Import: [0.7, 0.56]
    Q8 Boundaries: [0.85, 0.52]
    Q9 Reads: [0.3, 0.2]
    Q10 Accessibility: [0.2, 0.6]
    Q11 Recovery: [0.35, 0.66]
    Q12 Diagnostics: [0.55, 0.25]
```

Positions are a qualitative reading of the *Status and available evidence* column below (Required + dedicated tests = right; Proposed or operator-dependent = left), not a measurement.

| ID / priority | Scenario: stimulus and environment | Expected response and measurement | Status and available evidence |
| --- | --- | --- | --- |
| Q1 / highest — tenant isolation | Authenticated user A requests, mutates or imports transaction data owned by B, through REST or enabled MCP | No B-owned financial data returned or mutated; endpoint-appropriate forbidden/not-found/null result. Test both list filtering and direct-ID access | **Required.** [Investment transaction endpoint tests](../../code/FinanceManager.Tests.Integration/Features/Transactions/Investments/Controllers/OwnerInvestmentTradesControllerTests.cs) contain foreign-owner cases; [MCP endpoint tests](../../code/FinanceManager.Tests.Integration/Features/Mcp/McpEndpointTests.cs) exercise all read-only tool groups without cross-user leakage. These examples do not prove every endpoint |
| Q2 / highest — input/financial integrity | A period contains GBX quotes, buys/sells, fees/rebates, bond unit changes and different currencies | Correct principal/fee separation and quote-unit normalization; reconciled outputs for fixed fixtures. Missing price/FX/definitions must be distinguishable from a valid zero return | **Required.** [Ledger tests](../../code/FinanceManager.Tests.Unit/Application/Services/Investments/PortfolioPeriodLedgerTests.cs), [MWR tests](../../code/FinanceManager.Tests.Unit/Application/Services/Investments/PortfolioMoneyWeightedReturnServiceTests.cs), [TWR tests](../../code/FinanceManager.Tests.Unit/Application/Services/Investments/PortfolioTimeWeightedReturnServiceTests.cs), [attribution tests](../../code/FinanceManager.Tests.Unit/Application/Services/Investments/PortfolioReturnAttributionServiceTests.cs). Production-specific failures still need a reproducing fixture |
| Q3 / highest — safe hosted configuration | Start outside Development with missing JWT signing secret, origin allowlist, trusted proxies, or enabled-MCP certificates/config | Reject unsafe startup before serving traffic; invalid OAuth scope/audience, expired/revoked grant/token cannot authorize `/mcp` | **Required.** [Security composition](../../code/FinanceManager.Api/ApiSecurityExtensions.cs), [MCP security tests](../../code/FinanceManager.Tests.Unit/Api/Features/Mcp/OAuth/McpOAuthSecurityTests.cs), [MCP endpoint tests](../../code/FinanceManager.Tests.Integration/Features/Mcp/McpEndpointTests.cs). Host secret storage, certificate expiry and live proxy behavior require operator checks |
| Q4 / high — recoverable rendered state | Return to a card/list with a stored snapshot while the fresh fetch is slow, fails or races a newer context | Paint snapshot before fetch completion, still execute the fetch, keep painted content on failure, never overwrite a newer context, and avoid equal writes | **Required.** [Coordinator tests](../../code/FinanceManager.Tests.Unit/Components/Shared/Services/SnapshotRefreshCoordinatorTests.cs) cover ordering, refresh/failure/equality/races. [Snapshot guide](concepts/ui-snapshots.md) defines per-surface responsibilities; no device-level paint-time target has been measured here |
| Q5 / high — data/cache consistency | A committed owner-keyed transaction write changes balances and dashboard inputs; the next owner-scoped read follows | Invalidate corresponding entry/derived user cache tags so the next read reflects the new deltas; another owner's cache must remain isolated | **Required.** [CacheInvalidator](../../code/FinanceManager.Application/Dashboard/CacheInvalidator.cs), [cached repositories](../../code/FinanceManager.Infrastructure/Features/Transactions/Shared/Repositories), [SQLite owner-entry tests](../../code/FinanceManager.Tests.Integration/Repositories/SqliteOwnerEntryRepositoryTests.cs). Multi-instance invalidation is not established by process-local caches |
| Q6 / high — dependency failure | A configured price provider returns no data/errors/times out, or the caller cancels | Try eligible configured fallbacks; honor caller cancellation; expose missing/pending outcomes. Count attempts and provider outcomes instead of treating an empty result as success | **Required.** [Fallback price tests](../../code/FinanceManager.Tests.Unit/Application/Services/Stocks/FallbackStockPriceSourceTests.cs), [price provider tests](../../code/FinanceManager.Tests.Unit/Application/Services/Assets/InvestmentPriceProviderTests.cs), [HTTP resilience](../../code/ServiceDefaults/Extensions.cs). Configured timeout bounds are mechanisms, not a system response-time guarantee |
| Q7 / high — bounded import with partial failure | Import thousands of currency/bond rows, duplicates and conflicts; cancel or fail partway through persistence | Preserve documented duplicate/conflict/progress semantics, retain valid committed partial work, bound persistence batches and invalidate committed results | **Required.** [Currency import tests](../../code/FinanceManager.Tests.Unit/Application/Services/CashImportServiceTests.cs), [bond import tests](../../code/FinanceManager.Tests.Unit/Application/Services/BondImportServiceTests.cs), [SQLite currency batches](../../code/FinanceManager.Tests.Integration/Repositories/SqliteCurrencyImportBatchTests.cs), [SQLite bond batches](../../code/FinanceManager.Tests.Integration/Repositories/SqliteBondImportBatchTests.cs). No throughput target asserted |
| Q8 / high — maintainable boundaries | Add a feature with UI, transport, orchestration and persistence changes | Domain stays free of EF/ASP.NET/outer layers; Application stays independent of presentation/Infrastructure; browser reaches persistence through typed HTTP APIs | **Required.** [LayerDependencyTests](../../code/FinanceManager.Tests.Architecture/LayerDependencyTests.cs); CI builds architecture tests in Debug. Compiled dependency rules supplement code review; they do not measure cohesion or design quality |
| Q9 / medium — responsive reads | Compare a dashboard six-month read, range/filter interaction, account history page and 1/5/10-year financial series before/after an optimization | Validate nonempty correct responses, then report server time/allocation on the same machine and provider; add browser/network/concurrency measurements for user-perceived latency | **Server-time objective recorded** for dashboard, money flow, assets, analysis and one cash write: [10.5](#105-response-time-objective). The account history page, 1/5/10-year series, browser/network latency, a concurrency profile and production capacity have no target |
| Q10 / high — accessibility | Keyboard-only user navigates dashboard/account/forms on desktop and mobile in light/dark themes; assistive technology consumes financial visualization | Every actionable control is reachable/named/operable, visible focus is maintained, hidden navigation is excluded, and equivalent structured data/status exists | **Proposed acceptance baseline: WCAG 2.2 A/AA.** [2026-08-13 audit](audits/accessibility-audit.md) has scoped keyboard/axe evidence and identified gaps; no conformance certification or screen-reader speech verification was established |
| Q11 / high — operability/recovery | Database is unavailable, the process is live, or a schema release must be recovered | Readiness reports dependency failure, liveness remains separate, detail is Admin-only; recovery uses a tested backup/schema/artifact plan without assuming rollback undoes migrations | **Required behavior; proposed recovery objectives.** [Health implementation](../../code/ServiceDefaults/Extensions.cs), [PostgreSQL timeout/recovery tests](../../code/FinanceManager.Tests.Integration/Repositories/PostgresConnectionTimeoutTests.cs), [recovery runbook](operations/database-recovery.md). Docker tests can skip without Docker. RTO, RPO and actual backup-restore timings need operator agreement |
| Q12 / medium — diagnosability | API/provider/background processing fails | Correlatable ProblemDetails/log/trace/status information reaches authorized operators without secrets or tenant-bearing snapshot keys; recursive DB logging is prevented | **Required.** [Exception handler tests](../../code/FinanceManager.Tests.Unit/Api/Shared/Middleware/GlobalExceptionHandlerTests.cs), [logging tests](../../code/FinanceManager.Tests.Unit/Api/Features/Administration/Logging/DatabaseLoggerTests.cs), [Program filters](../../code/FinanceManager.Api/Program.cs). OTLP export and retention depend on host configuration |

## 10.3 Verification strategy and limits

```mermaid
flowchart TB
    subgraph Pyramid["Test layers — what each proves"]
        direction TB
        E2E["🖥 Manual UI on guest account<br/>mobile + desktop screenshots"]
        BEN["⏱ Benchmarks — SQLite, in-memory transport<br/>server-time objective (10.5)"]
        INT["🔌 Integration — WebApplicationFactory<br/>InMemory · SQLite · Docker PostgreSQL"]
        ARC["🏛 Architecture — ArchUnitNET on compiled IL"]
        UNIT["🧪 Unit + bUnit — services, controllers, components"]
    end
    E2E --- BEN --- INT --- ARC --- UNIT
    INT -. "≠ proof of" .-> SQL["SQL translation on production provider"]
    BEN -. "≠ proof of" .-> P95["Production / browser P95"]
```

Use the [testing guide](quality/testing.md) for executable commands and current test layouts. Unit tests cover calculations, controllers/services and bUnit component behavior. WebApplicationFactory exercises HTTP middleware/auth and service composition, commonly with EF InMemory overrides. Dedicated SQLite repository tests add relational behavior checks; Docker/PostgreSQL timeout tests exercise a real network/provider mechanism when Docker is available. These scopes complement each other: InMemory does not prove SQL translation, SQLite is not PostgreSQL/SQL Server, and a skipped Docker test is not a passed database check.

CI declares build, analyzers/format, vulnerability/CodeQL, unit, integration and architecture checks. Their declaration is not proof of a green current revision. No consolidated checked-in coverage percentage or agreed coverage threshold is claimed here. Manual UI/keyboard verification and scenario-specific integration tests are still needed where coverage is absent.

The [benchmark suite](quality/benchmarks.md) measures authenticated full-response server work through in-memory transport against seeded SQLite. It excludes Kestrel, sockets, TLS, concurrency, imports/exports, login hashing, background AI/admin work and OAuth/MCP. Validate endpoints before timing; measuring a 403 or empty response is not a useful baseline. SQLite decimal/date mappings and synthetic guest data prevent absolute production extrapolation. Its P95 column is taken over at most ten iteration results (averages, for reads); the `--latency` mode times single requests and is what the [response-time objective](#105-response-time-objective) is checked with. Neither describes browser or network P95.

The [2026-09-05 optimization audit](audits/performance-2026-09-05.md) is a static mechanism assessment. Its complexity illustrations and savings estimates are not measured speedups; opportunities overlap. Some paths have since changed, so revalidate each finding against the current implementation before remediation. The [accessibility audit](audits/accessibility-audit.md) is similarly date/route/tool scoped and explicitly lacks VoiceOver/NVDA/JAWS sessions. The [backend cleanup audit](audits/backend-cleanup.md) and [.NET 10 assessment](audits/dotnet10-upgrade/assessment.md) retain their historical context rather than assert present defects.

## 10.4 Targets requiring agreement

Before turning proposed scenarios into release gates, agree the supported relational providers, representative history/account sizes, expected concurrent users, device/network assumptions, acceptable browser and production API P95, a tighter [server-time objective](#105-response-time-objective), backup RPO/recovery RTO, accessibility acceptance evidence, and coverage focus. Record the agreed values and measurement setup here, then link real reports. This documentation migration introduces no fabricated targets or measurements.

## 10.5 Response-time objective

This is the first service-level objective (SLO) for Q9. It is a **server-time objective on a reference computer, not a promise about production**. It does not include Kestrel, the network, the browser, simultaneous users or the production database, and every cache it relies on is local to one process.

**Objective:** on the reference setup, 95 % of single requests to each endpoint in a group finish within the group's target.

| Group | Warm: measured P95 (runs 2 / 3) | Warm target | Cold: measured P95 (runs 2 / 3) | Cold target |
|---|---:|---:|---:|---:|
| Dashboard overview | 8.8 / 8.3 ms | **15 ms** | 41.5 / 40.4 ms | **60 ms** |
| MoneyFlow | 13.6 / 13.6 ms | **20 ms** | 13.0 / 12.0 ms | **20 ms** |
| Assets | 13.4 / 11.8 ms | **20 ms** | 15.5 / 15.3 ms, run 4 14.8 ms | **20 ms** |
| Analysis | 9.8 / 9.1 ms | **20 ms** | 9.0 / 9.4 ms, run 4 14.9 ms | **20 ms** |
| Writes (append a cash entry) | 11.2 / 9.9 ms | **15 ms** | not applicable | – |

A measured value is the P95 of the slowest endpoint in the group in that run.

**Only the dashboard overview has a warm and a cold case.** It is the only one of these requests stored in the application cache (`HybridCache`). MoneyFlow, Assets and Analysis run the same code in both columns, so their two columns are repeated measurements of one path, and each of these groups has one target taken from all of its runs.

**Rounding rule:** take the highest measured P95 (of each cache state for the dashboard; of all runs for MoneyFlow, Assets and Analysis), add 25 % for noise, and round up to the next 5 ms (the next 10 ms above 50 ms).

**Reference setup:** recorded 2026-12-26 on `develop` at `d937429ce` plus the `--latency` harness mode; Apple M1 Max (10 cores, 64 GB), .NET 11.0.0, Release build; 6 months of seeded demo data in SQLite; in-memory transport; one request at a time. Warm means the application cache is on. Cold means it stores nothing; other process caches, such as exchange rates, are not cleared. The [measurement report](../performance/1429-response-time-slo/README.md) has every endpoint, the method and the noise.

**Comparing a later run:** run the [`--latency` mode](quality/benchmarks.md#single-request-latency) warm and cold, twice at different times, on the same class of computer while it is otherwise quiet. A target is missed when an endpoint's P95 is above it in both runs. The targets are wide, so also compare each endpoint with the report to see a slowdown that still fits. The demo data is generated from the day it is seeded and was not committed, so a later run on a fresh six-month seed has data of the same shape, not the same rows: treat small differences as noise, and compare before and after a change on one kept seed. A different computer, runtime, history length or database needs its own measurement before its numbers mean anything here.

The objective is not a CI gate. **Tightening these targets is open and needs the user's agreement.**

See the [external development measurement](../performance/1433-development-latency/README.md) for the network baseline and pending authenticated comparisons.
