# 11. Risks and technical debt

[Architecture index](README.md)

This section migrates every concern, debt item, security/performance finding, high-churn warning, question and evidence reference from the former `docs/codebase/CONCERNS.md`. That scan was historical and named several paths that have since moved or disappeared. The review below distinguishes its original claims from **repository evidence checked on 2026-10-05**. It does not certify a live deployment, rotate credentials, settle product decisions or open adjacent implementation work.

## 11.1 Prioritized risk register

```mermaid
quadrantChart
    title Risk register — severity vs. current status
    x-axis Resolved --> Open
    y-axis Low / medium severity --> High severity
    quadrant-1 Act on these
    quadrant-2 Closed, keep guard
    quadrant-3 Closed
    quadrant-4 Monitor
    R1 Secrets: [0.58, 0.9]
    R2 DB parity: [0.85, 0.85]
    R13 Unverified host: [0.9, 0.93]
    R9 CORS: [0.08, 0.88]
    R10 JWT https: [0.12, 0.82]
    R3 Root artifacts: [0.1, 0.3]
    R4 Swallowed errors: [0.56, 0.44]
    R5 Import UI size: [0.36, 0.38]
    R6 FX latency: [0.22, 0.2]
    R7 PLN in money flow: [0.64, 0.16]
    R11 FX per day: [0.76, 0.46]
    R12 Process-local state: [0.9, 0.3]
    R8 CI solution path: [0.05, 0.12]
    R14 SW vs OAuth: [0.7, 0.75]
```

```mermaid
pie showData
    title Risk status (14 items)
    "Open (R2, R11, R12, R13, R14)" : 5
    "Partly addressed (R1, R4, R7)" : 3
    "Superseded / changed (R3, R5, R6)" : 3
    "Resolved (R8, R9, R10)" : 3
```

Placement follows each row's *original severity* and *current status* columns below; it is a reading aid, not a probability estimate.

| ID / original severity | Original concern and impact | Current evidence / status | Mitigation or next action |
| --- | --- | --- | --- |
| R1 / high | Committed development/test JWT keys and database details could leak or be reused | **Partially addressed.** [Development](../../code/FinanceManager.Api/appsettings.Development.json) and [test](../../code/FinanceManager.Api/appsettings.test.json) settings no longer contain a JWT signing key. Development still includes machine-specific integrated-auth SQL Server details and predictable seed passwords. [Security startup](../../code/FinanceManager.Api/ApiSecurityExtensions.cs) requires a host-supplied signing key outside Development; Development has an explicit insecure fallback | Keep secrets in User Secrets/environment/secret store; verify historical keys were rotated rather than assume removal rotates them. Keep predictable seeding strictly local; do not reproduce actual secrets in documentation |
| R2 / high | PostgreSQL orchestration versus SQL Server local config creates migration/reproduction/production-parity drift | **Still an open support-policy question.** [AppHost](../../code/AppHost/AppHost.cs) provisions PostgreSQL 17; [Production settings](../../code/FinanceManager.Api/appsettings.Production.json) declare PostgreSQL; Development points to SQL Server. [Provider selection](../../code/FinanceManager.Infrastructure/ServiceCollectionExtension.cs) supports both and infers from connection strings | Agree which engines are first-class; align local startup, migration checks and CI accordingly. See Q-A below; do not remove either provider during a documentation migration |
| R3 / medium | Published root static artifacts alongside source could misdirect onboarding/scanning/edits | **Historical claim superseded at this baseline.** Current tracked-root inventory does not contain the published site output described by the original scan. [CLAUDE.md](../../CLAUDE.md) now identifies [code/](../../code) as application source and warns against editing generated build output without asserting root site artifacts exist | Keep `code/` the application source of truth. Documentation, scripts, resources and guidance at the root remain legitimate maintained files. If publication adds generated output later, identify exact artifact ownership and reproduction before cleanup. See Q-B below |
| R4 / medium | Swallowed exceptions/default false/zero states hide API/provider failures | **Improved, still a review concern.** [LoginService](../../code/FinanceManager.Components/Features/Identity/Services/LoginService.cs) now maps login failures to typed outcomes and logs failures; refresh/develop login intentionally return false on failure. [GlobalExceptionHandler](../../code/FinanceManager.Api/Shared/Middleware/GlobalExceptionHandler.cs) standardizes unhandled API errors. The old StockPriceController path no longer exists; [InvestmentPriceProvider](../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs) exposes result status plus a convenience decimal API and retains a non-target-currency USD numerical fallback for missing historical FX | Preserve explicit unavailable/pending/error states through user-facing calls; review fallback/default consumers and denomination before changes. A default zero must not falsely assert a real zero valuation, and an uncached USD fallback must not be assumed to equal a target-currency amount |
| R5 / medium | Oversized currency-import UI code-behind concentrated parsing, validation and progress responsibility | **Changed since scan.** [Import component](../../code/FinanceManager.Components/Features/Transactions/Cash/Components/Import/ImportCurrencyEntriesComponent.razor.cs) is 259 lines at review, with shared upload/import pieces and [job tracking](../../code/FinanceManager.Components/Features/Transactions/Cash/Services/CurrencyImportJobTracker.cs). Original size assessment is not a current measurement of maintainability | Keep parsing/validation/persistence/progress responsibilities explicit and add focused regression coverage before further decomposition. Do not split only to satisfy a file-length target |
| R6 / medium | Repeated uncached exchange conversion in stock-price controller raises latency | **Original controller/TODO superseded.** [InvestmentPriceProvider](../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs) has converted price caching and prefetched FX series; [exact FX cache](../../code/FinanceManager.Application/Currencies/ExchangeRates/CachedCurrencyExchangeRateSource.cs) shares exact resolutions. Original `StockPriceController.cs` no longer exists | Reproduce/count current redundant calls before fixing; measure cold/warm paths and preserve FX provenance. Do not transplant the obsolete controller TODO |
| R7 / medium | Money-flow labels unfinished for stock accounts and hardcoded PLN could distort non-PLN results | **Partly remains with narrower evidence.** [LabelsValueService](../../code/FinanceManager.Application/MoneyFlow/LabelsValue/LabelsValueService.cs) processes currency accounts and retains `TODO: Add labels for stock accounts?`; the old MoneyFlowService is replaced by feature services. [CashFlowForecastService](../../code/FinanceManager.Application/MoneyFlow/CashFlowForecast/CashFlowForecastService.cs) explicitly assumes PLN for models without per-account currency | Decide intended label coverage/currency semantics and test non-PLN scenarios; do not claim all money-flow services still hardcode PLN |
| R8 / low, originally technical debt | CI used `FinanceManager.slx` while guidance named `.slnx`, confusing tools | **Resolved in current workflow.** [CI](../../.github/workflows/ci.yml) now sets `SOLUTION_PATH=./code/FinanceManager.slnx`, matching [solution](../../code/FinanceManager.slnx) and CLAUDE. Some historical instructions retained in audits describe earlier state | Use the current [testing guide](quality/testing.md); keep historical findings dated, and avoid reintroducing obsolete command forms |
| R9 / high, original A05 | Missing CORS config fell back to AllowAnyOrigin in every environment | **Resolved as described by original scan.** [AddApiSecurity](../../code/FinanceManager.Api/ApiSecurityExtensions.cs) rejects missing origins outside Development; unrestricted origin fallback is Development-only | Verify real hosted origins/proxy settings during deployment; retain startup validation. This is source evidence, not a live host check |
| R10 / high, original A05 | JWT `RequireHttpsMetadata=false` had no environment guard | **Resolved as described by original scan.** [AddApiSecurity](../../code/FinanceManager.Api/ApiSecurityExtensions.cs) now uses `!environment.IsDevelopment()`, alongside HTTPS/security headers and validated JWT settings | Preserve environment separation; verify TLS/public scheme through the trusted proxy. Metadata setting alone does not prove complete transport security |
| R11 / medium | FX range provider performs one HTTP request per day in batches of 50, making large windows dependency-sensitive | **Still true for the general provider path.** [Fawaz provider](../../code/FinanceManager.Infrastructure/Features/Currencies/Providers/FawazAhmedCurrencyApiClient.cs) batches 50; official providers, stored rates, exact caching and resolution budgets now reduce reliance on it | Measure unresolved-date workload and provider calls before choosing further batching/bulk/caching. Preserve out-of-range/not-yet-published/cancellation statuses |
| R12 / medium | Browser/in-process caches are not shared across instances, reducing hits and risking inconsistent invalidation | **Still an architectural limit.** [Program](../../code/FinanceManager.Api/Program.cs) registers HybridCache/memory cache without a distributed backend; browser snapshots are local. Job stores/channels and guest session state also require process-local review | Introduce coordinated cache/job/session behavior only when multi-instance requirements justify it; include invalidation ownership and restart semantics, rather than adding a distributed cache blindly |
| R13 / high, added by reconstruction | Backup/certificate/telemetry/runtime configuration may differ from repository intent | **Unverified external state.** [Deployment view](07-deployment-view.md) and runbooks describe requirements; neither proves active secrets, rotation, database separation, host tier or collector export | Operator verification and a restore/reconnect exercise establish actual behavior; agree RTO/RPO instead of inventing them |
| R14 / high, added 2026-12-06 | The published PWA service worker answers a GET navigation with cached `index.html` when the URL is not an asset-manifest URL, contains neither `/api/` nor `/hubs/`, and the cache holds `index.html`, so a browser navigation to `/connect/authorize` can receive the SPA shell instead of reaching OpenIddict | **Open, unverified end to end.** The fallback condition in [service-worker.published.js](../../code/FinanceManager/wwwroot/service-worker.published.js) does not exclude `/connect/`; MCP OAuth is disabled in the committed Production overlay, so impact applies where MCP is enabled and the worker controls the page | Exclude server-rendered OAuth routes (at least `/connect/`) from the index fallback and add an end-to-end authorization test before enabling MCP in a PWA-controlled origin |

R1 also carries forward the original OWASP A05 security-misconfiguration concern and its mitigation that the API has User Secrets/environment configuration support. The remaining gap is local defaults/details plus historical rotation verification. R9/R10 retain the original categories and resolved mechanisms. Risks share evidence and should not be counted as separate independent incidents merely because they appeared in multiple original tables.

The dormant accounts table, account links and running balances are gone since #1144, and no type lives in a `FinancialAccounts` namespace (an architecture test enforces it). Remaining naming debt: the cash label join table `CurrencyAccountEntryFinancialLabel` with its `CurrencyAccountEntryEntryId` column, and `FinancialLabels.BondAccountEntryEntryId`, keep their financial-account names, pinned in the EF configurations since #1143. Renaming them needs its own migration. [ADR 0008](decisions/0008-owner-keyed-transaction-ledger.md).

## 11.2 Historical performance, cleanup and accessibility debt

The migrated [performance audit](audits/performance-2026-09-05.md) preserves all ten original opportunities and their validation plans. It was a static audit with no latency, throughput, allocation or SQL-plan measurements; benefits overlap. Do not treat it as a current backlog in which every finding is still open. Current import services batch persistence, current exact FX caching preserves provenance, and current repository/history APIs include projections/paging; inspect the current code and tests for each opportunity before implementation.

The [accessibility audit](audits/accessibility-audit.md) records route/viewport/tool/commit-specific findings and lacks speech-session validation. Keyboard, focus, semantic controls, contrast and financial-chart alternatives remain quality areas requiring fresh assessment; this migration asserts no WCAG certification or current defect count. The [backend cleanup audit](audits/backend-cleanup.md) and [.NET upgrade assessment](audits/dotnet10-upgrade/assessment.md) likewise remain historical evidence, not automatic instructions to remove code or downgrade/upgrade dependencies.

## 11.3 Fragile areas and change strategy

The original scan reported counts over its preceding 90 days. Those counts are preserved for provenance and **have not been recalculated** for this baseline.

| Original area / scan count | Why the original scan flagged it | Current location and safe strategy |
| --- | --- | --- |
| Application composition / 21 changes | Many feature registrations converge here | [ServiceCollectionExtension](../../code/FinanceManager.Application/ServiceCollectionExtension.cs) plus feature registration files; change registrations narrowly and validate composition/dependencies |
| Infrastructure composition / 19 changes | Database selection, repositories, provider wiring and startup touch shared behavior | [ServiceCollectionExtension](../../code/FinanceManager.Infrastructure/ServiceCollectionExtension.cs); isolate provider wiring and check supported relational paths before changing it |
| API Program / 12 changes | Auth, CORS, HTTP/static hosting, SignalR and workers share startup | [Program](../../code/FinanceManager.Api/Program.cs) now delegates configuration; inspect middleware order, fail-fast guards and hosted side effects |
| Old StockPriceController / 10 changes | Pricing, provider, conversion and admin-import concerns crossed boundaries | Superseded by [InvestmentPriceProvider](../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs), investment endpoints and maintenance/backfill paths; unit plus endpoint regression coverage should target current callers |
| Old StockAccountDetailsPageContent `.razor`/`.razor.cs` / 10 each | High-change charts and account financial calculations | The account pages are removed (#1142); the portfolio cards on [AssetsPage](../../code/FinanceManager.Components/Features/Dashboard/Components/Pages/AssetsPage.razor.cs) replace them; keep their context/race/snapshot and financial behavior covered by focused component/service tests |

A historical churn count is not an empirical prediction of defects, and a renamed file does not by itself resolve the original responsibility concern.

## 11.4 Unresolved questions carried forward

**Q-A — Intended database baseline.** Is PostgreSQL via AppHost now the intended default local/runtime database, or should SQL Server remain a first-class supported path? Evidence now favors PostgreSQL for AppHost and production settings while SQL Server remains supported/configured for standalone Development. The repository does not settle support policy or the required provider CI matrix. Until explicitly decided, document both paths and avoid claiming provider removal.

**Q-B — Published root artifact ownership.** The original scan asked whether published static site artifacts should continue in this repository or `code/` should be the only maintained application source tree. Current tracked-root inventory no longer exhibits those published artifacts, so it is not a present cleanup blocker. [CLAUDE.md](../../CLAUDE.md) now explicitly treats `code/` as application source. The unresolved policy question concerns any future checked-in published output: identify exact targets, owners and reproduction before deciding to keep or remove it. Documentation, scripts, resources and instructions outside `code/` remain maintained repository content. This migration does not decide future publication policy.

Additional open evidence: historical key rotation (R1); deployed provider/proxy/tier/instance/secret configuration (R13); performance and recovery targets (section 10); and current accessibility acceptance evidence. These are explicit boundaries of knowledge, not unfinished arc42 sections.

## 11.5 Evidence provenance

The original concerns scan referenced the external Windows artifact `C:\Users\Miki\.copilot\session-state\56376e31-71d6-4b09-9990-a46379e6c3f3\files\codebase-scan.txt`. It is unavailable within this repository and has not been independently re-run; its original churn counts/claims are identified above as historical. Its repository evidence list comprised API Program, Development config, AppHost, the old MoneyFlowService and old LoginService. Current equivalents are linked throughout this section; historical paths must not be mistaken for files still present.

This review uses checked-in source/configuration and retained reports. It does not prove live incidents, compromised credentials, successful test runs, production performance, or remediation completion beyond the specific source changes described.
