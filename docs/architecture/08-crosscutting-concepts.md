# 8. Crosscutting concepts

[Architecture index](README.md)

```mermaid
mindmap
  root((Crosscutting))
    8.1 Financial semantics
      decimal amounts and quantities
      owner-pooled positions
      native currency until valuation
      typed result statuses
    8.2 Identity & isolation
      JWT + rotating refresh cookie
      owner from principal
      guest sandbox
      MCP OAuth
    8.3 Caching
      rendered snapshots
      TTL client cache
      HybridCache + owner tags
    8.4 Persistence & jobs
      shared AppDbContext
      in-process channels
    8.5 Resilience
      HTTP pipeline
      provider fallback chains
    8.6 Diagnostics
      ProblemDetails
      OpenTelemetry
      DB log sink
    8.7 Conventions
      layer tests
      colour roles
      shared motion
      status messages and undo
```

This section states concepts shared across feature slices. Detailed implementation guides remain under [concepts](concepts/integrations.md), [operations](operations/deployment.md), and [quality](quality/testing.md); those documents are part of this architecture set rather than competing architecture summaries.

## 8.1 Domain and financial semantics

Financial calculations run in Domain and Application; API endpoints enforce transport/security and invoke those services. Amounts, quantities, rates, fees and valuations use `decimal`. Dates are meaningful inputs: a transaction's trade date, a posting date, an observation date, and the user's selected valuation window are not interchangeable.

| Concept | Implemented rule / boundary | Evidence |
| --- | --- | --- |
| Transaction ownership | Portfolio calculations (valuation, MWR, TWR, attribution, fee drag, diversification) read the authenticated owner's pooled trades and bond/cash entries; individual endpoint/tool ownership must also be checked | [Bond reader contract](../../code/FinanceManager.Domain/Transactions/Bonds/Repositories/IBondTransactionReader.cs), [MWR service](../../code/FinanceManager.Application/Portfolio/Performance/PortfolioMoneyWeightedReturnService.cs) |
| Listing and price units | Market quotes use listing multipliers. Historical transaction principal uses its recorded currency: supported minor units such as GBX convert to the major currency with a fixed 0.01 factor independently of later listing metadata | [PortfolioPeriodLedger](../../code/FinanceManager.Application/Portfolio/Performance/PortfolioPeriodLedger.cs), [default currencies](../../code/FinanceManager.Domain/Currencies/Entities/DefaultCurrency.cs) |
| Historical transaction currency | Purchase-value FX, missing-price recovery, remaining buy cost and capital-flow projections use the recorded transaction currency. Enriching an incomplete listing does not change the denomination of its historical unit prices or fees; market quotes retain their own currency | [Transaction valuation](../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentTransactionValuationService.cs), [cost basis](../../code/FinanceManager.Application/MoneyFlow/Assets/AssetsServiceInvestment.cs), [capital projection](../../code/FinanceManager.Infrastructure/Features/Transactions/Investments/Repositories/InvestmentTransactionRepository.cs) |
| Period movement normalization | The ledger records purchase/sale principal, fee/rebate and bond contribution/withdrawal separately. It does not calculate valuation, FX, or returns | [Ledger implementation](../../code/FinanceManager.Application/Portfolio/Performance/PortfolioPeriodLedger.cs) |
| Money-weighted return | Buy/sell cash impact and bond unit changes become signed dated cash flows; opening valuation is negative, ending valuation positive; XIRR calculates annualized return | [MWR orchestration](../../code/FinanceManager.Application/Portfolio/Performance/PortfolioMoneyWeightedReturnService.cs), [XIRR calculator](../../code/FinanceManager.Domain/MoneyFlow/Services/XirrCalculator.cs) |
| Time-weighted return | Daily portfolio values and external flows form return periods; TWR builds pending flows separately from the ledger today | [TWR orchestration](../../code/FinanceManager.Application/Portfolio/Performance/PortfolioTimeWeightedReturnService.cs), [TWR calculator](../../code/FinanceManager.Domain/MoneyFlow/Services/TimeWeightedReturnCalculator.cs) |
| Attribution | Value change is decomposed without overlapping components; known fees are separated and market/valuation effect is the reconciliation residual after currency translation | [Attribution service](../../code/FinanceManager.Application/Portfolio/Performance/PortfolioReturnAttributionService.cs) |
| Savings rate | Salary actually posted in each calendar month minus negative cash outflows (every owned entry), excluding outflows resolved as Investment by the label classification catalog, which are returned as Invested; Left is salary minus spending minus invested; values use posting-date FX. Zero or net negative salary has no rate; negative savings remain negative. The What you keep card shows the current month and the months since the first salary in the last 12, adding up only months with a salary. Internal transfers require an Investment classification to be excluded | [SavingsRateService](../../code/FinanceManager.Application/MoneyFlow/SavingsRate/SavingsRateService.cs), [SavingsRateCard](../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/SavingsRateCard.razor.cs) |
| Missing inputs | Return services have `Unavailable`/`InsufficientData` checks for missing inputs, but scalar price wrappers and the USD numeric fallback can mask upstream FX gaps. These statuses do not guarantee detection of every incomplete or mis-denominated valuation | [Return result types](../../code/FinanceManager.Domain/MoneyFlow/Entities) |
| Owner-pooled positions | Cash, bonds and investments are valued per owner, not per account. Cash pools per currency (`UserId`, `CurrencyId`), bonds per definition (`UserId`, `BondDetailsId`) and investments per listing, from the sum of `ValueChange` / signed trade quantity; no running balance is stored. The Transactions feed's balance after each cash row and position after each bond row are computed on read per returned row, so a back-dated edit moves every later value. Net cash per currency counts as an asset when above zero and as a liability when below zero, so a loan nets against same-currency cash; there is no FX conversion between currencies (native sums, as before) | [Cash reader](../../code/FinanceManager.Infrastructure/Features/Transactions/Cash/Repositories/CashTransactionRepository.cs), [bond reader](../../code/FinanceManager.Infrastructure/Features/Transactions/Bonds/Repositories/BondTransactionRepository.cs), [OwnerLedgerWalk](../../code/FinanceManager.Domain/Transactions/Shared/OwnerLedgerWalk.cs), [integration tests](../../code/FinanceManager.Tests.Integration/Repositories/SqliteOwnerLedgerReadTests.cs) |
| Current cash balances | Reads include entries effective through the UTC as-of instant; daily chart dates are bucket labels. Every currency pools across the owner’s entries and equal posting timestamps resolve by entry ID. The forecast and recurring-payment detection cover every owned cash entry and the forecast converts each currency’s pooled balance like net worth; net worth and aggregate closing balances also include bonds and investments | [Currency balance](../../code/FinanceManager.Application/MoneyFlow/Balances/CurrencyBalanceService.cs), [forecast](../../code/FinanceManager.Application/MoneyFlow/CashFlowForecast/CashFlowForecastService.cs), [reconciliation regression](../../code/FinanceManager.Tests.Integration/Features/MoneyFlow/Controllers/CurrentBalanceReconciliationTests.cs) |
| Bond history | Definitions and owner-pooled entries jointly determine valuation. Each purchase accrues from its own posting date. On any day the rate with the earliest end date that has not passed applies, whatever order the rates were stored in; after the last one there is no interest. A definition keeps at least one rate and no two that end on the same day, but older data may break this and is still valued: of two rates with the same end date the one added first applies. Top-ups start at unit value. A sale consumes the oldest units first (FIFO), and the remaining lots keep their accrued interest, including after maturity ([#1262](https://github.com/avresial/FinanceManager/issues/1262)). The [return calculations](slices/portfolio-valuation.md) name and omit bonds with unusable rates together with all their cash flows. For included bonds, returns and the dashboard cash flow book a purchase at the unit value and a sale or redemption at what the position loses that day, its value before minus the value of the units kept (one shared payout calculation), so the kept value plus the payout equals the value before; capital keeps tracking principal. The API rejects more than two decimal places. For older rounded entries, the [bond balance review](slices/owner-ledger.md#bond-balance-review) lets the owner confirm a full redemption before correcting the final sale. Keep calculation methods, capitalization and rounding consistent across reads | [Rate schedule](../../code/FinanceManager.Domain/Transactions/Bonds/Valuation/BondRateSchedule.cs), [Bond dashboard context](../../code/FinanceManager.Application/Transactions/Bonds/Valuation/BondDashboardContext.cs), [pooled valuation](../../code/FinanceManager.Application/Transactions/Bonds/Valuation/PooledBondValuation.cs), [performance audit](audits/performance-2026-09-05.md) |

### Owner-pooled positions at a glance

```mermaid
flowchart LR
    subgraph Owner["One owner (UserId)"]
        direction TB
        subgraph Cash["Cash — partition (UserId, CurrencyId)"]
            C1["PLN: +5 000 −1 200 −8 000 = −4 200"]
            C2["EUR: +900"]
        end
        subgraph Bonds["Bonds — partition (UserId, BondDetailsId)"]
            B1["EDO: +10 units −2 units = 8 units"]
        end
        subgraph Inv["Investments — per listing"]
            I1["VWCE@XETR: +5 −1 = 4 shares"]
        end
    end
    C1 -->|"below zero"| LIA["Liability (PLN, native)"]
    C2 -->|"above zero"| AST["Asset (EUR, native)"]
    B1 -->|"units × accrued price<br/>(bond currency, native)"| AST
    I1 --> Q{"Listing has a quote?"}
    Q -->|no| CB["Remaining purchase cost<br/>→ requested currency · Not priced"]
    Q -->|"yes, FX available"| MV["qty × quote × FX<br/>→ requested currency"]
    Q -->|"yes, FX not yet published"| OM["Omitted from totals<br/>(Holdings leaves an unconvertible price blank)"]
    Q -->|"yes, historical FX unknown"| USDQ{"Quote in USD, or<br/>quote → USD rate found?"}
    USDQ -->|yes| USDF["USD fallback amount<br/>⚠ not requested currency (R4)"]
    USDQ -->|no| OM
    CB & MV & USDF --> AST
    C1 & C2 & B1 --> FX["Valuation-date FX"]
    I1 -->|native quote × units| FX
    FX & CB --> NW["Net worth and closing balance<br/>in settings currency"]
```

Each partition is the sum of signed `ValueChange` (or signed trade quantity); nothing stores a running balance. Net worth and Closing balance convert cash, bonds and quoted holdings at each day's rates. They omit amounts without a rate and identify the skipped currencies on each card. The historical USD fallback shown for other portfolio totals does not feed these balances. See [money flow](slices/money-flow.md#net-worth-composition). Example values are illustrative.

[NetWorthService](../../code/FinanceManager.Application/MoneyFlow/NetWorth/NetWorthService.cs), the assets and liabilities services and the balance services read the owner readers `GetPositions` (pooled balance per partition up to an instant, with the latest posting date) and `GetValueRange` (pooled balance before the range plus the ordered entries inside it). Two plain no-tracking queries run sequentially on the scoped context; there is no transaction, position cache or concurrent database work. [OwnerLedgerWalk](../../code/FinanceManager.Domain/Transactions/Shared/OwnerLedgerWalk.cs) is the single running-balance walk over such a range, used for every daily series. Net worth values each day at the walk-back instant (the time of day of the range end), while the balance and asset series value the end of each calendar day.

The range overload of net worth keeps bond histories only inside one invocation. [PooledBondValuation](../../code/FinanceManager.Application/Transactions/Bonds/Valuation/PooledBondValuation.cs) prepares one daily history per (bond, lot purchase date, remaining lot units) through the request end, using domain `BondEntry.GetPrice`, and reads it per day, so a long-held bond is not re-accrued from its anchor on every day. Histories never outlive the operation. The request-scoped `BondDashboardContext` exact-date lookup takes precedence, preserving sharing with other dashboard services. The pooled asset, bond closing-balance and currency asset series emit an explicit value for every day when the owner has any entry (zero once a balance turns negative or a bond is sold) and nothing when the owner has none. [Parity and allocation tests](../../code/FinanceManager.Tests.Unit/Application/Services/NetWorthServiceTests.cs) and [hosted overview parity tests](../../code/FinanceManager.Tests.Integration/Features/Dashboard/Controllers/DashboardLongHeldBondParityTests.cs) cover this boundary.

These buy/sell cash-impact semantics are established by the current implementation and its comments referencing issue #729. They are not a complete brokerage cash ledger: do not reinterpret buys as purely internal transfers without a deliberate model change. [ADR 0005](decisions/0005-normalize-portfolio-movements.md) captures the seam and its limits.

FX resolution retains source/status distinctions. [CachedCurrencyExchangeRateSource](../../code/FinanceManager.Application/Currencies/ExchangeRates/CachedCurrencyExchangeRateSource.cs) only caches successful exact stored/provider/same-currency resolutions as successes; carried rates must not masquerade as observations published on that day. A current-day unpublished rate can carry a retry time. Review [integration details](concepts/integrations.md) when changing fallback or historical date behavior.

[ConfirmedMissCurrencyExchangeRateSource](../../code/FinanceManager.Application/Currencies/ExchangeRates/ConfirmedMissCurrencyExchangeRateSource.cs) remembers past days with no rate for 24 hours in memory. For dates more than seven UTC days old, [ExchangeRateRepository](../../code/FinanceManager.Infrastructure/Features/Currencies/Repositories/ExchangeRateRepository.cs) also stores the provider chain’s confirmed `NotFound` result by directed pair and day in `ExchangeRateMisses`. A gap alone, a failed lookup or a pending publication never creates a row. Provider adapters report `NotFound` only for an answer they recognise as the provider having no rate for the day; an unrecognised answer (HTML, missing fields, unknown error page) is `Failed`. Stored direct and inverse rates take precedence. Each row records the UTC confirmation time. A row is not written while a provider that could publish a rate for that pair and day is switched off (NBP only for PLN pairs, neither NBP nor ECB on weekends), so switching it on takes effect at the next restart; until then such a day is remembered only in memory. An unset CSV folder does not count as switched off. Any other change to the providers, such as a new one or a new address, is picked up when the row expires. The rate date determines a stable lifetime of 60–120 days so a long range expires in stages. After both caches expire, the next lookup checks providers again. Another confirmed miss renews the timestamp, while a published rate is stored as usual. Guest sandboxes keep only the in-memory behavior.

[InvestmentPriceProvider](../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs) retains a historical USD numerical fallback when target-currency FX is unavailable; its comments explicitly prohibit caching that fallback under the requested-currency key. Current-day publication-pending returns separately. Therefore, status checks in return services do not alone prove that every positive numeric price is denominated in the requested currency; consumers and fixtures must account for this boundary. [Section 11](11-risks-and-technical-debt.md) records it as a review risk rather than claim the migration fixes it.

Return attribution reads the stored quotes for all its listing and day pairs in one query (`GetStoredPricesPerUnitAsync`), using the same market-day, quote-choice, conversion and cache rules as a single price. It never fetches from a provider; pairs without a stored quote still go through the single-price path. It returns the USD fallback like a single price does (without caching it), and stops at the first pair that has a quote but no price at all, because the result is then unavailable. It observes cancellation before each pair and during rate lookups.

Investment price caches include the guest session identity because each guest sandbox can reuse listing ids with different seeded quotes. The closing day of a price series resolves through the point-price path, using its weekday quote and preferring exact FX. While publication is pending, the chart can use the last known rate without caching it as an exact price. Before a listing has a market quote, pooled valuations use its remaining cost basis in the requested currency. The dashboard and Assets cards carry the pricing status with the amount. Dashboard and Assets totals omit a quoted position while its exchange rate is pending. The Assets Holdings card leaves gaps in its weekly price series and names positions excluded from the comparison when a price or rate is missing. The Investments value series includes an explicit closing zero after a final sale. If an open, previously quoted position cannot be converted, the series omits the incomplete day. Regression coverage: [price-provider unit tests](../../code/FinanceManager.Tests.Unit/Application/Services/Assets/InvestmentPriceProviderTests.cs) and [valuation API integration tests](../../code/FinanceManager.Tests.Integration/Features/Portfolio/Controllers/InvestmentValuationControllerTests.cs).

## 8.2 Authentication, authorization and tenant isolation

```mermaid
stateDiagram-v2
    [*] --> Anonymous
    Anonymous --> Authenticated : login → JWT (memory) + HttpOnly refresh cookie
    Anonymous --> Guest : demo login → guest JWT, sandbox, no refresh
    Authenticated --> Refreshing : API answers 401
    Refreshing --> Authenticated : CSRF + rotate refresh token → replay once
    Refreshing --> Anonymous : invalid / revoked / expired
    Authenticated --> Anonymous : logout (revoke refresh token, clear cookie)
    Guest --> Anonymous : sandbox expires (1 h) or logout
```

The browser uses a short-lived bearer JWT and a server-set HttpOnly refresh cookie. [LoginService](../../code/FinanceManager.Components/Features/Identity/Services/LoginService.cs) keeps the access token/session in memory, coalesces concurrent refreshes, and clears legacy browser session storage at logout. A script-readable presence cookie is only a restoration hint, not an authentication credential. Cookie-backed refresh/logout requests use antiforgery protection; [AuthController](../../code/FinanceManager.Api/Features/Identity/Controllers/AuthController.cs) owns the server endpoints.

[API security composition](../../code/FinanceManager.Api/ApiSecurityExtensions.cs) validates issuer, audience, signature and lifetime. Roles protect administrative surfaces; authentication alone does not prove account ownership. Controllers/repositories and tools must derive the effective user from the authenticated principal and reject access to another user's accounts. User identifiers supplied in route/body data are not authority.

Cash and bond entries have a required owner key. Cash also has a required currency, including PLN at ID 0. Negative guest owners are valid. All four ledgers use authenticated owner keys. Writes invalidate the owner’s derived reads. See the [migration runbook](operations/migrations.md#transaction-owner-keys).

CSV header mappings are shared across users. For the investment wizard, `?investment=true` scopes suggestions and saves to field names with the `Investment.` prefix in `CsvHeaderMappings`. Cash and bond suggestions use the unprefixed field names.

Guest sessions have their own lifecycle and optional InMemory sandbox; JWT validation rejects expired guest sessions. `/DevelopLogin/{login}/{page}` is a testing convenience; [DevelopLoginController](../../code/FinanceManager.Api/Features/Identity/Controllers/DevelopLoginController.cs) returns 404 in `Production` and `Release` environments. This is an environment guard, not a branch check. Follow the [usage skill](../../.claude/skills/finance-manager-usage/SKILL.md), and do not treat it as a production authentication mechanism.

MCP has a separate OAuth authorization-code/refresh flow and `mcp` scope/resource policy using OpenIddict reference tokens. A SPA JWT does not itself authorize `/mcp`. [McpUserContext](../../code/FinanceManager.Api/Features/Mcp/McpUserContext.cs) resolves the authenticated subject; [tools](../../code/FinanceManager.Api/Features/Mcp/Tools/TransactionTools.cs) read owner-scoped data and do not accept another user's identity. Disabled MCP returns 404 for its endpoint/discovery surface. Configured redirect URIs and PKCE are reconciled at startup. The authorization endpoint requires an explicit decision for each request before OpenIddict issues an authorization code. The decision uses the short-lived bridge identity and is independent of the token refresh grant. Owners can [revoke a single connection](06-runtime-view.md#65-oauth-authorized-mcp-tool-call) from User settings without ending other grants. Normal SPA logout and independent MCP grant revocation have distinct lifecycles; see [ADR 0004](decisions/0004-separate-mcp-authorization.md) and the [deployment runbook](operations/deployment.md).

### Password storage

[Password hashing](../../code/FinanceManager.Application/Identity/PasswordHash.cs) uses .NET PBKDF2-HMAC-SHA256 with
600,000 iterations, a fresh 16-byte random salt per write and a 32-byte derived key. The stored format identifies the
version and iteration count. New passwords use UTF-8. PostgreSQL `text` and SQL Server `nvarchar(max)` can store the
new value without a migration. The work factor follows the [OWASP Password Storage Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html).

Sign-in verifies stored hashes in constant time. Missing accounts and failed legacy verification also run a full
password derivation. Sign-in, registration and password reset share one budget per IP address, even when a token is
sent. Password change uses the auth budget of the signed-in user. Both budgets have the `RateLimiting:Auth` limit.
Sign-in also uses per-account lockout. Guest sandboxes have no password
credential, and use the existing guest sign-in path.

Existing SHA-256 hex hashes keep their original ASCII verification until successful sign-in. The API derives a new
hash from the typed password and replaces the old value only if it still matches under the user-row lock. A lost
race or a failed upgrade leaves sign-in intact. Upgrading a hash preserves refresh sessions
and MCP grants, and leaves `PasswordChangedAt` alone because the password itself is the same.

Sign-in returns an access token only after its refresh session is stored. That write checks, under the same lock, that
the verified password is still current, so a database error during a password change fails the sign-in.

### Password reset

The [password reset controller](../../code/FinanceManager.Api/Features/Identity/Controllers/PasswordResetController.cs)
reports SMTP availability to the sign-in page. It returns the same acceptance response for any valid address
and enqueues the request before account lookup. The bounded worker applies a per-instance rolling limit of five
attempts per normalized address per hour. The token table enforces three issuances per account per hour across
instances. Guest and development demo accounts are excluded. Pending email requests and address counters live in
process memory. Restart discards pending requests. A full queue drops new requests with the same response and at
most one warning a minute, and takes requests again as soon as it has room. The address table is bounded and forgets the address that has
been quiet the longest, so asking for many addresses does not block others. A failed delivery is recorded with
the error type only. It removes the undelivered link and does not count towards either limit, up to ten failures per
address and hour.

The worker uses the configured public URL and sends a 256-bit random token in the URL fragment. The browser
removes the fragment after reading it and sends the token in the reset POST body. The database stores its
SHA-256 digest and a 30-minute expiry by default. Issuing another link expires earlier links. A successful
redemption consumes the link, changes the password, clears login lockout and revokes refresh sessions and
OpenIddict authorizations and tokens for that account in one relational transaction. The database serializes
issuance, redemption, password changes, MCP grant creation and refresh writes on the user row on PostgreSQL and SQL Server.
Two refreshes of the same token that overlap both keep their
session; replaying a token that was already rotated still ends its family. A refresh that reaches the server just after
another tab's refresh was saved, with the old cookie, counts as such a replay and signs the browser out.

A password change in the settings or by an administrator also expires open reset links and ends the refresh sessions and
MCP grants of the account. The browser that changed its own password receives a new session. A change that
overlaps a reset checks the current password against the latest hash under the same lock. Signing out in another tab while the change
is still running does not end that new session, because the change cannot see the refresh cookie.

Both a reset and a password change store their time on the user (`PasswordChangedAt`) in that same transaction. An SPA
access token or MCP bridge cookie issued at or before that time cannot approve a new MCP connection, and a grant approved
while the reset or change runs is refused or revoked. Such a token cannot change a password either, which would otherwise
give an older administrator session a new one. Sessions carry
[their issue time in milliseconds](../../code/FinanceManager.Api/Features/Identity/Services/SessionIssuedAt.cs), so a sign-in
or refresh right after the change is accepted within the same second. A session without that time, issued before this
was introduced, is refused. No value on the user means that the password has not changed since then.

Already issued SPA bearer JWTs remain valid for normal API calls until expiry, including the JWT validator's clock skew:
up to 20 minutes with the default 15-minute lifetime. SignalR connections close when their authentication expires. The client then reconnects with a refreshed token, or stops after the
default reconnect attempts when the session has ended. Requests already executing can finish.
See the [SMTP setup](operations/deployment.md#password-reset-email).

## 8.3 Caching, rendered snapshots and invalidation

Three mechanisms solve different problems:

```mermaid
flowchart LR
    subgraph Browser
        SW["Service worker<br/>versioned shell assets;<br/>/api and /hubs always network;<br/>other navigations → cached index.html ⚠ incl. /connect/* (R14)"]
        SNAP["① Rendered snapshot<br/>paint first, <b>always</b> fetch"]
        TTL["② TTL state cache<br/>may <b>skip</b> the fetch"]
    end
    subgraph Server
        HY["③ HybridCache dashboard overview<br/>5 min · tag dash:u{id}"]
        DIST["Asset distribution<br/>recomputed on every hit"]
        QT[("Stored PriceQuotes &amp; ExchangeRates<br/>durable, not a cache")]
    end
    SNAP -->|fetch| API["API"]
    TTL -->|"fetch when expired"| API
    API --> HY --> DBc[("Ledger")]
    HY -->|hit| DIST
    W["Owner write"] --> INV["CacheInvalidator<br/>removes dash:u{id} + global:u{id}"] --> HY
    API --> QT
```

The service worker activates a new asset version only after old clients close; it never caches API or hub responses ([PWA guide](concepts/pwa.md)).

| Mechanism | Location | Contract |
| --- | --- | --- |
| Rendered UI snapshot | Browser local storage, `ISnapshotService` / `ISnapshotRefreshCoordinator` | Paint last rendered content promptly, **always** fetch, compare rendered content, skip equal writes, preserve painted content on failure |
| Time-based client data cache | `LocalStorageStateCacheService` and browser state | Reuse fetched data during its validity window; can skip the request; choose explicitly rather than substitute it for a snapshot |
| Server read cache | HybridCache dashboard read-model cache, invalidating entry-repository decorators and exact FX memory cache | Reuse derived dashboard reads; entry writes invalidate affected owner scopes; no shared distributed backend is shown in default registration |

The [snapshot guide](concepts/ui-snapshots.md) is the detailed contract. [SnapshotRefreshCoordinator](../../code/FinanceManager.Components/Shared/Services/SnapshotRefreshCoordinator.cs) holds no surface state; the caller owns the version gate. Keys must incorporate user and relevant currency/date/filter context. Persist rendered content, not transient selection/paging/expanded state. The financial-account Contracts extraction preserves DTO type names, JSON names/order, numeric enums, dates and labels so previously stored investment transaction/valuation snapshots remain readable. Storage failures are best effort; a stale asynchronous refresh cannot overwrite a newer context. Diagnostics use snapshot type names instead of owner-bearing keys.

[CacheInvalidator](../../code/FinanceManager.Application/Dashboard/CacheInvalidator.cs) removes `dash:u{userId}` and `global:u{userId}` tags together. A saved or removed manual price can affect every user, so it removes the `dash` tag that all overviews carry and renews the listing's version in the keys of cached prices ([rule A14](slices/assets-pricing.md#rules-that-must-hold)). The entry decorators invalidate the owners represented in committed writes. `AddHybridCache()` alone does not establish multi-instance cache consistency. Browser snapshots are local to that browser and must not be treated as server truth or authorization. [ADR 0003](decisions/0003-separate-ui-snapshots-and-data-caches.md) records the rationale and alternatives.

[CachingDashboardQueryService](../../code/FinanceManager.Application/Dashboard/CachingDashboardQueryService.cs) keeps the five-minute overview cache scoped by user, currency and normalized UTC start/end bounds. A cache miss composes all surfaces once in a scope that the shared fill owns. The fill carries the authenticated guest ID into that scope and can continue while an overview caller is still waiting. Cache hits revalue only the asset type/account distributions in the caller's scope through the same services as the direct Assets endpoints, returning a new overview without mutating the shared cached object. Price-provider refreshes can change valuations independently of user-write invalidation; the distribution therefore must not reuse its older aggregate value. Other overview surfaces retain the existing TTL and user-tag invalidation.

Both paths use `IAssetsService.GetEndAssetsDistribution`: typed services run sequentially in registration order, and the owner's holdings are valued once per call. The type view shows Cash, Bond and Stock; the breakdown view (labelled Breakdown on assets and Currency on liabilities) shows one row per currency, per held bond definition and per held listing ticker, with the exchange added only when two held listings share a ticker. Rows carry no account id, so they are not links. Only projected rows are retained within that operation; there is no service-lifetime valuation cache or shared mutable snapshot. Investment type totals include negative valuations while breakdown rows keep only positive values in listing order. Standalone distribution endpoints retain their existing projections. This preserves a single browser request and snapshot-first paint; aggregate hits recompute the paired distribution without recomputing the full overview. The default Dashboard range ends on the last tick of the current UTC day. Same-day visits can share a cached overview and an unchanged browser snapshot. Equal bounds share a cache entry regardless of how the user selected the range. Intraday cutoffs have their own entries. The price provider's own quote/FX freshness policy is unchanged. Owner transactions invalidate the same `dash:u{userId}` tag, proven by the [owner invalidation test](../../code/FinanceManager.Tests.Integration/Features/Dashboard/Controllers/DashboardOwnerTransactionInvalidationTests.cs). The dashboard overview, assets distribution and liabilities distribution snapshots use `:v2` keys, and the navigation menu cache schema is version 2, so snapshots that still hold account names and `/AccountDetails/{id}` links, or an Assets/Liabilities link flag computed before pooling, never paint. Regression evidence: [Dashboard API freshness tests](../../code/FinanceManager.Tests.Integration/Features/Dashboard/Controllers/DashboardAssetsDistributionFreshnessTests.cs).

The [PWA guide](concepts/pwa.md) covers installation, service-worker assets and offline shell behavior. Offline/static shell caching does not guarantee offline financial writes or fresh financial data. Program marks service-worker metadata and the manifest `no-cache` so update checks can observe new versions.

## 8.4 Persistence, consistency and background work

EF Core repositories implement Domain contracts. The provider/connection precedence and guest stores are described in [section 7](07-deployment-view.md). Investment writes can use `IAtomicOperation` backed by EF transactions; check the specific use case before assuming an entire workflow is atomic.

Hosted workers consume in-process channels for currency imports, price backfill, [missing prices](slices/assets-pricing.md#fetching-missing-prices-again), insights and labeling. SignalR publishes user/job progress; job stores/channels and guest sessions are process-local unless their specific implementation persists state. A process restart or additional instance can therefore change work/progress behavior. Queued submission is not proof of completed persistence. Inspect cancellation, committed partial work, conflict handling and invalidation before altering import batching.

Apply schema changes using the [migration guide](operations/migrations.md) and use the [recovery runbook](operations/database-recovery.md) for backup/restore. SQLite benchmarks and EF InMemory tests do not establish PostgreSQL/SQL Server migration compatibility.

## 8.5 Provider coordination and resilience

Provider adapters belong to Infrastructure and are accessed through application/domain contracts. [Integration details](concepts/integrations.md) list configuration and external boundaries. AI fallback is dynamically configured rather than universally fixed to one provider order. Registered adapters include LM Studio, OpenRouter, GitHub Copilot SDK (`GitHub` provider) and Ollama; stock providers include Alpha Vantage, Twelve Data and EODHD; official/general FX sources have their own ordered resolution chain.

```mermaid
flowchart TB
    subgraph AppLevel["Application level — provider fallback chains (price, FX, AI)"]
        CHAIN["Try provider 1 → 2 → 3 by configured priority"]
        CHAIN -->|"empty / error / timeout"| NEXT["next provider"]
        CHAIN -->|"caller cancelled"| STOP["propagate, no fallback"]
    end
    subgraph HttpLevel["HTTP level — per HttpClient"]
        direction LR
        TT["Total timeout<br/>90 s (≤ 300)"] --> RT["Retry ×3<br/>backoff + jitter<br/>safe methods only"] --> CB["Circuit breaker"] --> AT["Attempt timeout<br/>30 s (≤ 120)"]
        OPT["Resilience handlers removed:<br/>AlphaVantageClient · AlphaVantageFxClient · TwelveDataClient ·<br/>Alpha Vantage / Twelve Data / EODHD symbol resolvers ·<br/>EurostatInflationIndexProvider (5 s, one attempt, cached)<br/>(local quota budgets: Alpha Vantage and Twelve Data only)"]
    end
    CHAIN --> TT
    AT --> NET(("Provider"))
```

[ServiceDefaults](../../code/ServiceDefaults/Extensions.cs) supplies bounded HTTP attempt/total timeouts, retries with exponential backoff and jitter, a circuit breaker and service discovery. Unsafe HTTP methods have retry disabled by default. Provider-local quotas, timeouts, symbol mapping, capability checks and explicit provider selection still matter. [FallbackStockPriceSource](../../code/FinanceManager.Application/Assets/Pricing/FallbackStockPriceSource.cs) orders providers by priority, falls through on empty/error/timeout, and propagates caller cancellation; requested-provider selection is a separate path. AI exhausted-fallback behavior can produce an aggregate failure or empty response depending on outcomes. Neither fallback nor retry guarantees that data exists or that services are available. See [ADR 0002](decisions/0002-compose-external-provider-fallback.md).

## 8.6 Errors, diagnostics and configuration

[GlobalExceptionHandler](../../code/FinanceManager.Api/Shared/Middleware/GlobalExceptionHandler.cs) and ProblemDetails provide a consistent unhandled API failure envelope. Feature-specific result/status models distinguish expected cases such as insufficient financial data, rate-limited login, ownership failures and import conflicts. Do not replace actionable failures with a success-shaped zero/default. Client refresh and snapshot paths intentionally preserve usability on recoverable failures and log diagnostics; that is different from claiming fresh results were obtained.

```mermaid
flowchart LR
    REQ["HTTP API request"] --> EX{"Unhandled?"}
    EX -->|yes| PD["GlobalExceptionHandler<br/>ProblemDetails response"]
    EX -->|no| RS["Typed result / status DTO"]
    WK["Hosted worker"] -->|exception| WL["Log (all workers)"]
    WL -.->|"cash import"| JS["Job status Failed<br/>+ SignalR status push"]
    WL -.->|"investment import"| JI["Job completes with an error<br/>in its polled result"]
    HB["SignalR hub method"] -->|exception| HE["SignalR error to caller + log"]
    REQ & WK --> OTEL["OpenTelemetry<br/>traces · metrics"]
    OTEL -->|"OTEL_EXPORTER_OTLP_ENDPOINT set"| COL["OTLP collector"]
    REQ & WK & HB --> LOG["ILogger"]
    LOG -->|"filtered: no EF / SignalR noise"| LQ[["Log queue"]] --> LP["LogEntryPersistence worker"] --> LDB[("LogEntries")]
    LDB --> RET["LogRetention worker"]
    LDB --> ADM["Admin logs page + hub · maintenance log API"]
```

OpenTelemetry instruments ASP.NET Core, HTTP clients, runtime metrics, Npgsql and FinanceManager business diagnostics. Export requires the configured OTLP endpoint. Database-backed logs travel through a queue/persistence worker and retention worker; Program filters EF/SignalR/connection noise from the sink to prevent recursion. HTTP resilience callbacks redact dependency diagnostics; tokens, provider keys, raw sensitive payloads and owner-bearing cache keys should not be logged. Admin log/progress/detail endpoints remain authorization boundaries.

Configuration is composed from environment settings, secrets and options, with startup validation for security-sensitive values. Production startup must fail for missing required secrets/allowlists; local insecure defaults are explicitly Development-only. Never copy local/test seeding credentials into hosted settings. Default settings and configured provider priorities are evidence of intent, not a description of deployed secret values.

## 8.7 Development conventions and evolution

Each layer wires its services through its composition extensions. Feature-oriented namespaces and folders group slices inside the established layers. Razor components use typed clients; Domain must stay independent of EF/ASP.NET, and browser projects must stay independent of Infrastructure. [Architecture tests](../../code/FinanceManager.Tests.Architecture/LayerDependencyTests.cs) enforce these constraints against compiled assemblies.

Follow [coding conventions](concepts/coding-conventions.md), [testing guidance](quality/testing.md), [CLAUDE.md](../../CLAUDE.md) and the [documentation maintenance guide](maintenance.md) when evolving the system. Add a prospective ADR for significant boundary/consistency/deployment decisions; these reconstructed ADRs must not be mistaken for original design approvals.

### Color usage

The UI palette is defined in [`App.razor`](../../code/FinanceManager/App.razor); `Secondary` stays amber, close to `Primary`, so amber must signal "important or clickable".

```mermaid
flowchart LR
    A["Accent · amber<br/>actions · selected · one key figure"]:::amber
    M["Muted text<br/>descriptions · footnotes · hints"]:::muted
    G["Success<br/>gains"]:::ok
    E["Error<br/>losses"]:::err
    W["Warning<br/>alerts"]:::warn
    classDef amber fill:#FFB300,color:#000
    classDef muted fill:#9e9e9e,color:#000
    classDef ok fill:#2e7d32,color:#fff
    classDef err fill:#c62828,color:#fff
    classDef warn fill:#b23c00,color:#fff
```

- **Accent (amber, `Primary`/`Secondary`):** actions (buttons, links), the selected/active state, and at most one key figure per card.
- **Muted text:** descriptions, subtitles, footnotes, period labels, empty-state hints and their decorative icons use the `mud-text-secondary` class (`var(--mud-palette-text-secondary)`), not `Color.Secondary`.
- **Semantic colors (`Success`, `Error`, `Warning`):** gains, losses and alerts only.

Both themes must keep muted text readable; production renders dark, local sandboxes render light.

Each surface has one background colour. Use these values instead of writing new ones:

| Surface | Value | Dark | Light |
|---|---|---|---|
| Page, app bar, bottom bar, navigation menu | `--mud-palette-background` | `#121212` | `#f5f5f5` |
| Card | `--mud-palette-surface` | `#1e1e1e` | `#ffffff` |
| Dialog, menu, side panel, tooltip | `--fm-raised` | `#2a2a2a` | `#ffffff` and a shadow |
| Panel or input inside another surface | `--fm-nested` | 6% white | 4% black |

The navigation menu and the bottom bar float without a shadow: a thin line (`--mud-palette-lines-default`) outlines them, and the page fades out just above the bottom bar. Messages stand on `--fm-bottom-bar-height`, and the end of a page keeps clear of `--fm-bottom-bar-space`, which includes the fade.

`App.razor` holds the first two and [`app.css`](../../code/FinanceManager/wwwroot/css/app.css) the other two. Inside MudBlazor dialogs and popovers `--mud-palette-surface` already equals `--fm-raised`. `app.css` gives MudBlazor and ApexCharts tooltips these colours, so charts set no tooltip theme. [`index.html`](../../code/FinanceManager/wwwroot/index.html) repeats the page colour for the boot screen. The [consent page](../../code/FinanceManager.Api/wwwroot/css/mcp-consent.css) loads neither file, so it repeats the page colour and the nested fill too.

There is one amber, one red and one warning orange. Use these values instead of writing new ones:

| Role | Value | Dark | Light |
|---|---|---|---|
| Amber fill, border or mark, or a decorative icon with a text label | `--mud-palette-primary` | `#ffa000` | `#ffb300` |
| Text on an amber fill | `--mud-palette-primary-text` | 87% black | 87% black |
| Amber text, link, focus ring, or icon that carries the meaning alone | `--fm-primary-text` | `#ffa000` | `#805100` |
| Amber tint behind a selected item or icon | `--fm-primary-tint` | 17% primary | 17% primary |
| Error, destructive action | `--mud-palette-error` | `#ef9a9a` | `#c62828` |
| Warning | `--mud-palette-warning` | `#ffb74d` | `#b23c00` |

The types in a value chart keep their colour wherever they are drawn, alone or together. A colour here always has a name beside it:

| Role | Value | Dark | Light |
|---|---|---|---|
| Cash (striped for cash owed) | `--fm-value-cash` | `#ffab00` | `#d38d00` |
| Bonds | `--fm-value-bonds` | `#2fa79b` | `#00897b` |
| Investments | `--fm-value-investments` | `#7678d8` | `#4a4bb0` |

Small icons next to a visible label, such as the label chips, the round transaction icons and the empty states, stay bright amber in the light theme. This is the product owner's choice: they are below 3:1 there, so the label must carry the meaning. An icon without a label, such as an icon-only button, uses `--fm-primary-text`.

Derive other tints and hover shades from them with `color-mix`. The consent page repeats the ambers too. Charts, the diversification bands and merchant logos have their own colours; [`AccentColorSourceTests`](../../code/FinanceManager.Tests.Unit/Pwa/AccentColorSourceTests.cs) lists the stylesheets that may write one.

### Motion

[`motion.css`](../../code/FinanceManager.Components/wwwroot/css/motion.css) holds the one easing (`--fm-ease`) and the durations, all taken from the Transactions page. Use these values instead of writing new ones.

| Value | Use for |
| --- | --- |
| `--fm-motion-appear` (220 ms) | New content fading in (`fm-appear`) |
| `--fm-motion-pop` (240 ms) | A panel opening beside its button |
| `--fm-motion-glide` (350 ms) | A selection moving to another option |
| `--fm-motion-open` / `--fm-motion-close` (380 / 300 ms) | A section folding open and shut, a view stepping in (`fm-step-in`) |
| `--fm-motion-sheet-in` / `--fm-motion-sheet-out` (460 / 280 ms) | A sheet or drawer at a screen edge |
| `--fm-motion-draw` (650 ms) | A chart line drawing |

- **Animate only** to show what changed, where something came from, or that a tap was registered. Leave everything else alone.
- **Reduced motion:** movement goes inside `@media (prefers-reduced-motion: no-preference)`; without it the end state shows at once.
- **No replay:** cards show saved data and then refresh ([UI snapshots](concepts/ui-snapshots.md)), so tie an animation to the user's action, never to a component or card being mounted. Charts built on `TimeSeriesValueCard` draw without animation for this reason.
- **Expandable sections** use [`Fold`](../../code/FinanceManager.Components/Shared/Components/Fold.razor). It keeps closed content mounted but inert. Its content renders after the surrounding markup, so copy a `for` index into a local first.
- **View switches** in `.fm-view-toggle` get the gliding highlight from `app.css` without further work.
- **Dragging to reorder** uses [`DashboardCardGrid.razor.js`](../../code/FinanceManager.Components/Features/Dashboard/Components/DashboardCardGrid.razor.js), which also scrolls the page and handles the arrow keys. A single column of rows sets `data-arrange-list`, as the answer order of the AI providers does.
- **MudBlazor** menus, dialogs, drawers and expansion panels keep their own animations; do not add a second one. Scoped CSS does not reach popover and dialog content, so style those from a global stylesheet.

### Status messages and undo

Every result, error and delete is told in one place: the bar over the middle of the content in the top bar. A page injects [`StatusMessages`](../../code/FinanceManager.Components/Shared/Services/StatusMessages.cs) and says what to tell; [`StatusBar`](../../code/FinanceManager.Components/Shared/Components/Status/StatusBar.razor) in the layout shows it. Do not add a snackbar or a page alert for a result.

| Call | Use for |
| --- | --- |
| `Show(text)` | Something worked. Leaves after 5 seconds. |
| `Show(text, undo)` | Something worked and the server can take it back. |
| `Show(text, actionName, action)` | Something worked and there is a next step. It stays until it is answered or closed. |
| `ShowError(text, tryAgain, about)` | Something failed. With `tryAgain` it stays until it is answered. With `about` it replaces the earlier error about the same thing. |
| `Settle(about)` | What failed before worked now, so its error goes, also when it still waits behind an Undo. |
| `Delete(key, name, send, deleted)` | Deleting a record. No question is asked; it can be undone for 7 seconds. |

- **A deleted record is only hidden.** The page leaves out what `IsDeleted(key)` names and redraws on `Changed`, which it stops listening to when it is disposed. The request is sent when the 7 seconds are over, when the next result or delete takes the bar, or at sign-out. Moving to another page does not change this.
- **Closing or reloading the tab** during those seconds sends nothing, so the record is still there next time.
- **A failed delete** brings the record back and says why.
- **When the question was skipped** because there was nothing to lose, let the server check that when the delete arrives, as for an asset without listings (`onlyEmpty`).
- **Before an action that must not see the deleted record**, such as reusing its name, await `SendDeletesAsync()`. When it returns false, stop: the delete failed and the user is already told.
- **A button that works on the page**, such as Undo from the server or Try again, leaves together with the page. A page that was disposed while it was loading must not tell its failure any more.
- **Ask a question only** when nothing can be taken back and much would be lost: deleting the own account, removing a user, deleting an asset with listings and saved prices, removing a label (it is taken off all users' transactions), discarding edits. Once confirmed, send it at once and tell the result with `Show` or `ShowError`; no Undo on top of a question.
- **An Undo sent to the server must not overwrite a newer change.** For labels it names the value it expects to replace (`expectedName`, `ExpectedValue`); when that is not stored any more the answer is `412`, the page shows what is stored and offers no Try again. [LabelChangeService](../../code/FinanceManager.Application/Labels/Changes/LabelChangeService.cs) takes a lock before it reads, so label renames, removals and spending types are checked and written one at a time on PostgreSQL and SQL Server; the last Salary label therefore survives overlapping requests.
- **Content that could not be loaded** keeps its notice where the content would be.
- **Not moved yet:** the admin Alerts page and the sign-in pages.

### Historical cash dividends

[DividendPayment](../../code/FinanceManager.Domain/Portfolio/Dividends/Entities/DividendPayment.cs) records cash actually received, with an explicit payout currency and historical received date. API requests must supply the received date. Receipt amounts display two to eight fractional digits, retaining significant recorded precision. It is independent of the Buy/Sell trade ledger. Create, correction and deletion do not post cash entries, change quantities, alter portfolio valuation/returns or feed the Paycheck Estimator. Values are displayed in their recorded currency without FX conversion or mixed-currency totals. The first slice deliberately excludes tax/per-share calculations, forecasts, imports and reinvestment. These boundaries keep a manual income record from silently changing existing financial calculations.

### Transaction history and running values

Mixed-kind and filtered history shows cash and bond deltas. The Transactions page paints its last first page from the owner-scoped `transactions-first-page:v1` snapshot and always refreshes it; any transaction change the session publishes deletes it ([UI snapshots](concepts/ui-snapshots.md#the-transactions-page-one-entry-own-changes-failed-refreshes)). The dashboard's Transaction log card uses the owner- and count-scoped `transaction-log:v3` snapshot key, which holds the same typed items. Its existing refresh and invalidation rules apply. Deposits, bond quantities and trades keep their original denominations.
