# 6. Runtime view

[Architecture index](README.md)

```mermaid
flowchart LR
    subgraph Sync["Request / response"]
        R1["6.1 Snapshot refresh"]
        R2["6.2 Valuation & price retrieval"]
        R4["6.4 Login & token refresh"]
        R5["6.5 MCP tool call"]
        R6["6.6 Transaction history"]
        R7["6.7 Welcome or Dashboard"]
        R8["6.8 Guest sandbox"]
        R9["6.9 FX rate resolution"]
    end
    subgraph Async["Background / push"]
        R3["6.3 Cash import job"]
        R10["6.10 AI insights & labels"]
        R11["6.11 Price backfill"]
    end
```

These sequences trace representative implementations. They omit framework internals and describe code paths, not measured latency or production execution. Feature request processing normally follows component → typed HTTP client → authenticated controller → application service/repository; some endpoints use repository contracts directly.

## 6.1 Rendered snapshot refresh

Example surface: [InvestmentEarningsCardContainer](../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/Assets/InvestmentEarningsCardContainer.razor.cs). It resolves user/currency/period context, claims a refresh version, and delegates rendered-state reuse to [SnapshotRefreshCoordinator](../../code/FinanceManager.Components/Shared/Services/SnapshotRefreshCoordinator.cs).

```mermaid
sequenceDiagram
    participant Card as Card container
    participant Gate as RefreshVersionGate
    participant Coordinator as SnapshotRefreshCoordinator
    participant Store as ISnapshotService
    participant Load as Fresh-load delegate
    Card->>Gate: Claim version
    Card->>Card: Resolve and verify user, currency, period
    Card->>Coordinator: RunAsync(request, claimed version)
    Coordinator->>Store: GetAsync(key)
    Store-->>Coordinator: Snapshot or missing
    Coordinator->>Gate: IsCurrent(version)
    alt Version already superseded
        Coordinator-->>Card: Superseded
    else Current run
        alt Snapshot maps to matching rendered model
            Coordinator->>Card: OnSnapshotPainted(model)
        else Missing or mismatched snapshot
            Coordinator->>Card: OnSnapshotMissing if provided
        end
        Coordinator->>Load: FetchAsync always invoked
        alt Fresh load fails
            Load-->>Coordinator: Exception or timeout
            Coordinator-->>Card: Failed, preserving painted model
        else Fresh load returns
            Load-->>Coordinator: Fresh model
            Coordinator->>Gate: IsCurrent(version)
            alt Superseded while loading
                Coordinator-->>Card: Superseded, no fresh paint or write
            else Model is unchanged or empty
                Coordinator-->>Card: Unchanged or Empty, no write
            else Changed model
                Coordinator->>Card: OnRefreshed(model)
                Coordinator->>Gate: IsCurrent(version)
                opt Still current
                    Coordinator->>Store: SetAsync(rendered snapshot)
                end
                Coordinator-->>Card: Refreshed
            end
        end
    end
```

Context validation belongs to the caller's `ToModel`, not to a global TTL. The example checks user id, currency id, start date, and end day before accepting a model. Every run that reaches the load stage invokes its fresh delegate, including a usable snapshot hit. That delegate must actually fetch fresh data; passing through a separate TTL cache would defeat the intended freshness rule.

Read failures fall through to fresh loading: unreadable snapshots are evicted best-effort, canceled reads are not evicted. A failed load retains the painted model and reports a blocking failure only when no useful model exists. Equal rendered content does not repaint or rewrite merely because timestamp metadata changed. Persistence failure is logged after the fresh model is rendered; it does not undo the paint. The coordinator's version checks prevent older loads from replacing the current run's model/snapshot. Details and surface-specific interactive-state rules are in [UI snapshots](concepts/ui-snapshots.md).

The Dashboard's fresh delegate calls one aggregate overview endpoint. The client sends whole calendar days as ISO dates (`YYYY-MM-DD`). The API interprets them in UTC, from midnight on the start day through the last tick of the end day. Timestamp bounds retain their time of day. The default 31-day range includes postings through the last tick of today in UTC and rolls over at UTC midnight. The "1M" choice of the range selector gives that same range; its other choices start at midnight and end at the current time, and custom dates end at the end of the last day or the current time, whichever is earlier. See [DateRangeHelper](../../code/FinanceManager.Components/Shared/Helpers/DateRangeHelper.cs). Its five-minute server cache retains non-distribution surfaces, while [CachingDashboardQueryService](../../code/FinanceManager.Application/Dashboard/CachingDashboardQueryService.cs) revalidates asset type/account distributions on cache hits at the exact requested range bounds. Cache misses already calculate those distributions and do not repeat them. A distribution refresh failure propagates to the existing snapshot error path, retaining painted content; a successful empty distribution replaces the old content. The shared card renderer and browser request count are unchanged.

## 6.2 Investment account valuation and price retrieval

The current model uses asset listings and price quotes. It replaces the old documentation's `StockPriceHttpClient → StockPriceController → StockPriceProvider → StockPriceRepository` chain, whose cited paths no longer exist.

```mermaid
sequenceDiagram
    participant UI as Investment UI
    participant Client as InvestmentValuationHttpClient
    participant API as InvestmentValuationController
    participant Value as InvestmentValuationService
    participant Trades as InvestmentTransactionRepository
    participant Price as InvestmentPriceProvider
    participant Ingest as PriceQuoteIngestionService
    participant Cache as IMemoryCache
    participant Quotes as PriceQuoteRepository
    participant Source as Provider-specific price source
    participant FX as CurrencyExchangeService
    UI->>Client: Get portfolio value in currency as of date
    Client->>API: GET api/InvestmentValuation/Value/...
    API->>API: Resolve the caller from the principal and check the currency
    API->>Value: GetUserValueByListingAsync(user id)
    Value->>Trades: GetHoldingsByUserAsOf(user id, date)
    Trades-->>Value: Net quantities by listing, pooled across accounts and unlinked trades
    loop Nonzero holding
        Value->>Price: GetPricePerUnitAsync(listing, target currency, date)
        Price->>Cache: TryGetValue(guest scope, listing and its price version, currency, day)
        alt Cached successful price
            Cache-->>Price: Price
        else Cache miss
            Price->>Price: Read listing and choose market day
            Price->>Quotes: GetLatestOnOrBefore(listing, day end)
            alt No stored quote
                Price->>Ingest: FetchAndStoreAsync(listing, lookback range)
                Ingest->>Ingest: Lock listing, recheck coverage and enabled symbols
                Ingest->>Source: GetDailySeries(provider, symbol, range)
                Source-->>Ingest: Prices or empty result
                Ingest->>Quotes: Upsert normalized quotes if returned
                Price->>Quotes: GetLatestOnOrBefore again
            end
            opt Quote exists and currency differs
                Price->>FX: Resolve historical/current conversion result
                FX-->>Price: Rate, publication pending, or unavailable
            end
            opt Positive result in requested currency
                Price->>Cache: Store for 60 minutes
            end
        end
        Price-->>Value: Price or scalar zero for unavailable result
        Value->>Value: Add quantity times positive price
    end
    Value-->>API: Value per listing (controller sums the total)
    API-->>Client: JSON decimal
    Client-->>UI: Render result
```

Evidence: [typed client](../../code/FinanceManager.Components/Features/Portfolio/HttpClients/InvestmentValuationHttpClient.cs), [controller](../../code/FinanceManager.Api/Features/Portfolio/Controllers/InvestmentValuationController.cs), [valuation](../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentValuationService.cs), [price provider](../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs), [quote ingestion](../../code/FinanceManager.Application/Assets/Pricing/PriceQuoteIngestionService.cs), [quote repository](../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/PriceQuoteRepository.cs).

Capital (remaining cost basis) and benchmark series are separate services alongside portfolio valuation: [capital series](../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentCapitalSeriesService.cs) and [benchmark that invests the same money](../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentBenchmarkService.cs).

Historical purchase valuation follows a separate currency boundary: [transaction valuation](../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentTransactionValuationService.cs), remaining-buy cost and capital flows convert the recorded transaction amounts using their transaction currency. Filling an incomplete listing's currency later changes quote metadata, not historical trade denominations. The investment transaction list, history page and holding metadata endpoints, and each page of the `/Transactions` feed (`TransactionLog/ItemsPage`), await missing-price recovery before returning their responses; the feed recovers only the trades on the returned page, so the page size bounds provider calls. Recovery batches stored prices in the recorded currency, then requests and saves remaining prices one listing, currency and date at a time. Each price update applies only while the stored trade is still unpriced and has the same listing, currency and date, so an edit saved during the provider call is never reverted. [Price recovery](../../code/FinanceManager.Application/Transactions/Investments/InvestmentTransactionPriceRecoveryService.cs). [Financial semantics](08-crosscutting-concepts.md#81-domain-and-financial-semantics).

Important branches:

- The controller returns missing-account/currency and forbidden-owner responses before valuation. Date-range endpoints reject reversed ranges.
- Price cache hits avoid repository reads. Stored quotes use latest-on-or-before semantics, and weekends map to a prior market day; this is not a guarantee of a newly published quote for every requested date.
- Fetching orders enabled listing symbols by provider priority and primary status, serializes per listing, and records failed/successful attempts. Recent symbol failures have a 15-minute cooldown. Days missing between stored prices are asked for at most once per 30 days (1 day for recent days), from the source next to them ([rules A11 and A12](slices/assets-pricing.md#rules-that-must-hold)). Registered daily sources include Alpha Vantage, Twelve Data, and EODHD; [fallback source](../../code/FinanceManager.Application/Assets/Pricing/FallbackStockPriceSource.cs) returns empty on exhausted failures while honoring caller cancellation.
- Provider quotes are multiplied by the listing price multiplier and normalized from minor quote units such as GBX into GBP before storage. Raw price/currency and provider metadata remain in the quote.
- Typed price results can report `NotYetPublished` with a retry time. The scalar `GetPricePerUnitAsync` wrapper maps unavailable results to zero; account valuation omits nonpositive prices. A numeric total therefore can represent partial pricing rather than complete valuation.
- Historical conversion can fall back to USD when the requested FX is unavailable. Such fallback values are not cached under the requested-currency key; the remaining interpretation risk is recorded in [chapter 11](11-risks-and-technical-debt.md).
- Series valuation batches transaction reads and prices each distinct listing; EF operations stay sequential. Price-series FX retrieval is batched by currency/range with documented gap-fill behavior; its closing day uses the point resolver’s market quote and prefers exact FX. A final sale still produces a closing zero. Guest price cache keys include the sandbox session identity. See [integration details](concepts/integrations.md) and [financial concepts](08-crosscutting-concepts.md).

## 6.3 Asynchronous currency import and conflict resolution

```mermaid
sequenceDiagram
    participant Browser as Import component / job tracker
    participant API as CashTransactionsController
    participant Store as CashImportJobStore
    participant Queue as CashImportJobChannel
    participant Worker as CashImportBackgroundService
    participant Import as CashImportService
    participant Hub as CashImportHub
    Browser->>API: StartImport(currency id, entries)
    API->>API: Resolve owner and validate currency
    API->>Store: CreateOwnerJob(user, currency, total)
    API->>Queue: QueueJob(job request)
    API-->>Browser: 202 Accepted with job id
    Browser->>Hub: JoinJob(job id), authenticated
    Hub->>Store: CanAccessJob(job, authenticated user)
    Hub-->>Browser: Join owned job group
    Queue-->>Worker: Read queued job
    Worker->>Store: TrySetRunning
    Worker->>Worker: Create DI scope
    Worker->>Import: ImportOwnerEntries with progress/conflict callbacks
    loop Batches / discovered conflicts
        Import-->>Worker: Progress and each conflicting day's conflicts
        Worker->>Store: Update counters / add the day's actionable conflicts and keep its file rows
        Worker->>Hub: ImportStatusUpdated / ConflictDiscovered
        Hub-->>Browser: Notify job group
    end
    Import-->>Worker: Import result
    Worker->>Worker: Evaluate financial alerts
    Worker->>Store: Mark completed, or failed on exception
    Worker->>Hub: Publish final status
    Browser->>API: GET import/jobs/{jobId}, authenticated
    API->>Store: Get status scoped to user
    API-->>Browser: Status or 404
    opt User selects sides for conflicts
        Browser->>API: POST import/jobs/{jobId}/resolve
        API->>API: Require exactly one side per decision and one side per day
        API->>Store: Resolve owned conflicts day by day
        API->>Import: ReplaceOwnerDays for the days kept as imported (one serializable operation)
        opt Saved entries changed since the review
            API->>Store: Reopen the days and store the fresh comparison
            API-->>Browser: 409, nothing saved
        end
        API->>API: Invalidate user cache and evaluate alerts
        API->>Hub: Publish updated status
        API-->>Browser: Updated status
    end
```

Evidence: [controller](../../code/FinanceManager.Api/Features/Transactions/Cash/Controllers/CashTransactionsController.cs), [channel](../../code/FinanceManager.Api/Features/Transactions/Cash/Services/CashImportJobChannel.cs), [worker](../../code/FinanceManager.Api/Features/Transactions/Cash/Services/CashImportBackgroundService.cs), [job store](../../code/FinanceManager.Api/Features/Transactions/Cash/Services/CashImportJobStore.cs), [hub](../../code/FinanceManager.Api/Features/Transactions/Cash/Hubs/CashImportHub.cs), [import service](../../code/FinanceManager.Application/Transactions/Import/CashImportService.cs), [browser tracker](../../code/FinanceManager.Components/Features/Transactions/Cash/Services/CurrencyImportJobTracker.cs).

Job lifecycle held by [CashImportJobStore](../../code/FinanceManager.Api/Features/Transactions/Cash/Services/CashImportJobStore.cs):

```mermaid
stateDiagram-v2
    [*] --> Queued : 202 Accepted
    Queued --> Running : worker TrySetRunning
    Running --> WaitingForResolution : actionable conflict found
    WaitingForResolution --> Running : all decided, rows remain
    WaitingForResolution --> Completed : all decided, all rows processed
    Running --> Completed : finished, no open conflicts
    Running --> CompletedWithConflicts : finished, conflicts open
    WaitingForResolution --> CompletedWithConflicts : finished, conflicts open
    Running --> Failed : exception
    WaitingForResolution --> Failed : exception while rows remain
    Completed --> [*] : dropped 5 h after last update
    CompletedWithConflicts --> [*] : dropped 5 h after last update
    Failed --> [*] : dropped 5 h after last update
```

The queue is bounded to 256 requests, uses one reader, and waits when full; `202` follows successful queue admission, not completed persistence. The worker publishes progress with a 200 ms throttling interval and a final update. Status polling complements events that can race group subscription. Store and queue are process-local; restart does not preserve queued jobs/status. The worker uses the host shutdown token, not the original HTTP request token. Shutdown cancellation exits processing; other exceptions mark the job failed and publish status. Import effects and job metadata have different persistence lifetimes.

Cash imports start with `POST api/transactions/cash/import?currencyId=`: the job store records the owner and currency as the job scope at creation, the worker calls `ImportOwnerEntries` for the stored owner and currency, and status, hub join and conflict decisions are authorized by the owner alone. Decisions apply per UTC day. Keeping the imported side makes that day of the currency match the file: the owner's entries that pair with a file row stay untouched (labels and descriptions survive), the others are deleted and the file's unpaired rows inserted in one `IAtomicOperation` (a transaction on relational providers), so the day ends matching the file. Picking the existing side is a skip and changes nothing. A request that picks both sides for one day is `400`; the plan limit is rechecked for the net increase, and when the save fails every day the request resolved, on either side, is reopened (and the job put back to waiting for decisions) so it can be retried. When the saved entries of a day changed since its review, the request is `409`, nothing is saved and the job holds the fresh comparison ([imports](slices/imports.md#conflict-detection)). Owner bond imports are synchronous and return their conflicts directly.

## 6.4 Browser login and token refresh

```mermaid
sequenceDiagram
    participant Browser as Browser LoginService / HTTP handler
    participant Login as LoginController
    participant Users as User and lockout services
    participant Refresh as RefreshTokenService
    participant API as Protected API
    participant Auth as AuthController
    Browser->>Login: Credentials
    Login->>Users: Check lockout, authenticate normalized login
    Users-->>Login: User or failure
    Login->>Login: Generate access JWT
    Login->>Refresh: Issue rotating refresh token
    Login-->>Browser: Access token plus HttpOnly refresh cookie
    Browser->>API: Bearer JWT request
    API-->>Browser: 401 when access token invalid/expired
    Browser->>Auth: GET csrf-token when needed
    Auth-->>Browser: Antiforgery request cookie/token
    Browser->>Auth: POST refresh with cookie and CSRF header
    Auth->>Auth: Validate antiforgery token
    Auth->>Refresh: ValidateAndRotate
    Refresh-->>Auth: Successful rotation or invalid/revoked/expired
    alt Successful rotation and user still exists
        Auth-->>Browser: New JWT plus rotated refresh cookie
        Browser->>API: Replay original request once
        API-->>Browser: Feature response
    else Refresh fails
        Auth-->>Browser: Failure, clear invalid cookie where applicable
        Browser->>Browser: Clear local session and redirect to login
    end
```

Evidence: [LoginController](../../code/FinanceManager.Api/Features/Identity/Controllers/LoginController.cs), [AuthController](../../code/FinanceManager.Api/Features/Identity/Controllers/AuthController.cs), [TokenRefreshRedirectHandler](../../code/FinanceManager.Components/Shared/Services/TokenRefreshRedirectHandler.cs), [LoginService](../../code/FinanceManager.Components/Features/Identity/Services/LoginService.cs), [API security](../../code/FinanceManager.Api/ApiSecurityExtensions.cs).

Ordinary login normalizes case, checks account lockout, validates credentials, and resets lockout on success. Recording activity, queueing insights, and issuing refresh tokens are best-effort side effects: access JWT success can still occur when one fails. Guest login takes a separate sandbox path and does not issue persistent rotating refresh tokens. The handler excludes auth endpoints from automatic refresh, buffers bodies for replay, and retries only once after refresh; cookies alone do not authorize the feature API.

Refresh/logout use antiforgery validation and the rotating server-side token state. Replaying a revoked refresh token can revoke its family. The browser-side storage is session convenience rather than an ownership/security authority. The [develop login controller](../../code/FinanceManager.Api/Features/Identity/Controllers/DevelopLoginController.cs) supports `guest` and an opt-in seeded `testuser`, returns 404 in Production/Release, and returns 503 if the test account has not been seeded. Use the repository's [app usage skill](../../.claude/skills/finance-manager-usage/SKILL.md) for the `/DevelopLogin/{login}/{page}` UI route when testing.

## 6.5 OAuth-authorized MCP tool call

```mermaid
sequenceDiagram
    participant Client as Configured MCP client
    participant Browser as User browser
    participant OAuth as OpenIddict / authorize controller
    participant Bridge as OAuth bridge controller
    participant MCP as MCP endpoint and tools
    participant Repo as User-scoped repositories
    Client->>OAuth: Discovery / authorization request with resource, scope, PKCE
    opt No valid authorization session
        OAuth-->>Browser: Redirect to sign in
        Browser->>Browser: Sign in through ordinary UI
        Browser->>Bridge: Submit the browser access token and return URL
        Bridge->>Bridge: Validate non-guest user, return URL and antiforgery
        Bridge-->>Browser: Set authorization session cookie and redirect
        Browser->>OAuth: Resume connect/authorize
    end
    OAuth->>OAuth: Validate resource, scope and current user
    OAuth-->>Browser: Show registered app, callback host and read permissions
    Browser->>OAuth: Submit Allow or Don't allow
    OAuth->>OAuth: Validate session, antiforgery and single-use request
    alt User allows
        OAuth-->>Client: Authorization code redirect with state
        Client->>OAuth: Exchange code and PKCE verifier at connect/token
        OAuth-->>Client: Reference access token and optional refresh token
        Client->>MCP: Tool request with OAuth access token
        MCP->>MCP: Validate token, mcp scope and resource audience
        MCP->>Repo: Resolve authenticated user and scoped operation
        Repo-->>MCP: Results for authorized scope
        MCP-->>Client: Tool result
    else User declines
        OAuth-->>Client: access_denied redirect with state
    end
```

Evidence: [MCP registration/mapping](../../code/FinanceManager.Api/Features/Mcp/McpFeatureExtensions.cs), [security](../../code/FinanceManager.Api/ApiSecurityExtensions.cs) and [OpenIddict setup](../../code/FinanceManager.Api/Features/Mcp/OAuth/McpOAuthServiceCollectionExtensions.cs), [authorize controller](../../code/FinanceManager.Api/Features/Mcp/Controllers/McpOAuthController.cs), [bridge](../../code/FinanceManager.Api/Features/Mcp/Controllers/McpOAuthBridgeController.cs), [return URL/token validation](../../code/FinanceManager.Api/Features/Mcp/OAuth/McpOAuthAuthentication.cs), [McpUserContext](../../code/FinanceManager.Api/Features/Mcp/McpUserContext.cs), [tool groups](../../code/FinanceManager.Api/Features/Mcp/Tools).

MCP uses stateless HTTP transport and tool groups for identity (`who_am_i`), transactions (`list_transactions`, `get_transaction`, addressed by `kind` and `transactionId`), investments (`get_investment_portfolio`), and reference data (`list_reference_data`). The transaction tools merge the owner cash, bond and investment streams newest first (posting time, then id, then kind), match `query` only against descriptions and labels, and never expose or search the cash counterparty or a trade note. Server instructions ask the client to call `who_am_i` before user-specific work; tool-side identity scoping is the enforceable boundary. Authorization uses reference tokens and validates persisted authorization/token entries. Ordinary browser JWTs are only used to establish the short-lived bridge session; the MCP endpoint requires its dedicated policy, `mcp` scope, and configured resource audience. Each new authorization requires consent, including with a valid bridge session. The five-minute decision is bound to the signed-in user, the bridge session and the exact request. It can be submitted only once. The page uses antiforgery and disallows framing. OpenIddict handles the validated callback and token exchange. A refresh for an existing connection does not require consent. The authorize controller rejects invalid resource/scopes; the bridge rejects guest identities and return URLs outside the configured authorization origin/path. PKCE plain is disabled; configured clients control PKCE requirements.

When the decision store is full the server returns 503 before offering either choice. [Connected apps](../../code/FinanceManager.Api/Features/Mcp/Controllers/ConnectedAppsController.cs) uses the SPA identity for GET and DELETE at `/api/connected-apps` and `/api/connected-apps/{id}`. [McpConnections](../../code/FinanceManager.Infrastructure/Features/Mcp/OAuth/McpConnections.cs) scopes both queries by subject. Each approval has its own authorization. New grants store the validated callback host and optional port in OpenIddict properties. Older grants show an unknown host. Last use reflects recorded refresh redemption, not individual tool calls. Revoking the authorization invalidates the entire token family, including a refresh response that races the deletion.

Connected apps examples show the [desktop list](concepts/screenshots/connected-apps-1280-dark.png), [mobile list](concepts/screenshots/connected-apps-390-light.png), [desktop confirmation](concepts/screenshots/connected-apps-1280-light.png) and [mobile confirmation](concepts/screenshots/connected-apps-390-dark.png).

Consent page examples with invented data are available for [desktop dark](concepts/screenshots/mcp-consent-1280-dark.png), [mobile dark](concepts/screenshots/mcp-consent-390-dark.png), [desktop light](concepts/screenshots/mcp-consent-1280-light.png) and [mobile light](concepts/screenshots/mcp-consent-390-light.png).

When `McpOAuth:Enabled` is false, the MCP endpoint/discovery mappings return 404 and authorization/bridge actions are disabled. The committed Production overlay sets it false; enabling it requires valid clients, issuer/resource URLs and production signing/encryption certificates. Configuration does not establish that a production rollout has occurred. [MCP tests](../../code/FinanceManager.Tests.Integration/Features/Mcp) cover selected endpoint/security behavior; [integrations](concepts/integrations.md) provides configuration details.

## 6.6 Transaction history

The Transactions page loads currency and label choices independently of the first page of events. The first page runs through the snapshot workflow of [6.1](#61-rendered-snapshot-refresh): a stored page of the same filters paints at once, the fresh request always runs, and later pages wait until a refresh succeeds. Changing the date range, kind, currency, direction, label or search cancels the old request and resets the cursor. The rows, balance and Insights values of the previous selection stay on screen, dimmed and inert, until the new ones arrive, so the page keeps its height; if a request fails, they give way to the error. After the user's own change the old rows are cleared instead, because they may be wrong. Later pages load as the end of the list nears the viewport (`InfiniteScrollSentinel`) and append to the existing day groups; a failed page waits for the user's "Try again". The feed gets owner identity from the authenticated request and reads events by persisted owner. A successful mutation reloads the active selection from the first page. Every row edits and deletes through the owner routes of its kind, so linked and unlinked rows behave alike.

```mermaid
sequenceDiagram
    participant P as TransactionsPage
    participant HC as Typed HTTP client
    participant C as TransactionLogController
    participant S as TransactionLogService
    participant R as Cash · bond · investment · dividend readers (one scoped DbContext)
    participant PR as InvestmentTransactionPriceRecoveryService
    P->>HC: range, kinds, currencies, direction, labels, search, cursor?
    HC->>C: GET TransactionLog/ItemsPage/{userId}
    C->>C: owner from principal must equal userId, else 403
    C->>S: GetItemsPage(owner, query)
    loop each selected stream, sequentially
        S->>R: read pageSize + 1 rows after cursor
    end
    S->>S: merge by (time desc, entry id, kind) and build next cursor
    S->>R: BalanceAfter / PositionAfter for returned cash and bond rows
    S-->>C: page
    opt page contains trades
        C->>PR: RecoverMissingPricesAsync(page trades)
        PR->>PR: skip priced trades, fetch only unpriced ones
    end
    C-->>HC: items + (cursorDate, cursorKind, cursorEntryId)
    HC-->>P: append to day groups
```

When the unfiltered default range is empty, the page looks up the newest older transaction and offers **Show from** if one exists. Selecting it widens the date range for the feed and Insights together. An empty range the user picked offers the next longer preset instead, without another request. The text also says why the chart above is not empty. The charts follow the selected kinds and currencies but not the search, labels or direction; when one of those is active, **all transactions** beside the dates says so.

The page reads top to bottom as a daily feed: the balance section with its date range, a sticky search and filter bar, then the list. [Direction, kind, currency and label filters](../../code/FinanceManager.Components/Features/Dashboard/Components/TransactionFilterPanel.razor.cs) sit in one panel and apply on tap: a modal bottom sheet below the desktop breakpoint, a non-modal panel beside the list from there on. The filter panel shows how many entries match, and screen readers hear it after a search or filter change; the number is the sum of the Range change line counts, so it needs no request of its own and stays hidden while that request runs or after it fails.

An expanded row renders its details on first use. A cash row adds a smoothed balance trend of the 14 days around the entry, read from `CashBalance` and cached per currency and window by [`TransactionTrendCache`](../../code/FinanceManager.Components/Features/Dashboard/Components/TransactionTrendCache.cs) until a transaction changes. The space for the chart is reserved while the request runs, so the row keeps its height; a failed request says "Not available" there. Bond trends come from `BondEntryValuation` and trade trends from the loaded trades, without a request.

From the desktop breakpoint (`Lg`) the search bar and list share the width with an [Insights column](../../code/FinanceManager.Components/Features/Transactions/Insights/Components/TransactionsInsights.razor.cs). Below it, the same cards open in an Insights drawer with trapped focus. Escape and the overlay close the drawer and return focus to the header menu button. Switching to desktop also closes it. The page passes the same `TransactionLogQuery` to `ItemsPage` and the [Range change card](slices/owner-ledger.md#transaction-log) so the card can total the whole filtered range, including dividends in their payout currency. The card flags unpriced trades and refreshes when the selection or transactions change, following the [UI snapshot guide](concepts/ui-snapshots.md).

Selecting only Bonds or Investments shows [Asset appreciation](../../code/FinanceManager.Components/Features/Transactions/Insights/Components/AssetAppreciationCard.razor). It values open positions as of the selected end date, grouping by bond denomination or listing currency. The selected currencies filter the groups. The card paints a snapshot for the same selection and refreshes after transaction changes.

The chart above the list shows the types the filter selects together: investments, bonds and cash stacked, with their total as the main amount. Dividends count as investments, and search, direction and label filters do not change it. [`TransactionValueHero`](../../code/FinanceManager.Components/Features/Transactions/Components/TransactionValueHero.razor.cs) reads [daily values](slices/owner-ledger.md#transaction-log) once per selection, paints a matching snapshot and refreshes after transaction changes. Every state (loading, chart, error, empty) is drawn in the same fixed-height [`BalanceHeroFrame`](../../code/FinanceManager.Components/Features/Transactions/Components/BalanceHeroFrame.razor), so the page below does not move. Nothing else that depends on the filters may sit above the search bar: the matured bond hints and the bond balance review follow it, and change only when the new rows arrive.

[`TransactionValueChart`](../../code/FinanceManager.Components/Features/Transactions/Components/TransactionValueChart.razor) has no tooltip: its header shows the day under the finger, the mouse or the arrow keys, and the last day otherwise. It is drawn as SVG by [`TransactionValueChartModel`](../../code/FinanceManager.Components/Features/Transactions/Shared/Models/TransactionValueChartModel.cs) instead of ApexCharts, whose own stacking does not show a debt taken off the top. Cash owed is the striped band between the other parts and the total. An unknown value leaves a gap and is never drawn as zero; the header then names what the total leaves out. [Its script](../../code/FinanceManager.Components/Features/Transactions/Components/TransactionValueChart.razor.js) reports only a new day, at most once per frame, and only the header and the day marker render again. The chart is a slider to assistive technology, which reads the day the arrow keys land on; following the pointer does not change what it reads. One type alone keeps its capital and benchmark lines and its gain or loss against capital.

The [Top movers card](../../code/FinanceManager.Components/Features/Transactions/Insights/Components/TopMoversCard.razor) gets the same `TransactionLogQuery` sent to [`TopMovers`](slices/owner-ledger.md#transaction-log) and lists the five largest inflows and outflows with an All / In / Out toggle. Entries are ranked across currencies in the settings currency but shown in native amounts, with bonds in units. Notes identify currencies excluded for lack of an exchange rate and count trades excluded for lack of a price. The card paints a snapshot into an empty card when its filters and range days match and its request started after the latest recorded transaction change. Like Range change, it is loaded by the insights host, so switching between the column and the drawer does not request it again. It reloads when the exact range or filters change and after transaction changes.

The page writes as well as reads. The Add button opens one dialog with a cash, bond, investment or dividend toggle, which hosts the entry forms (the owner comes from the principal) and calls `api/transactions/cash`, `bonds`, `investment`, or `api/dividends` (through `OwnerDividendsController`, reusing the shared dividend form from the Assets dividend card). Cash and bond saves announce the change through `TransactionDataSynchronizationService`, which reloads the list; the investment and dividend forms do not, so the dialog raises `OnSaved` and the page publishes `NotifyTransactionsChangedAsync()` (its own subscriber then reloads the list once). The cash, bond and investment import wizards publish it as well once entries are committed (a bond import with imported rows, accepted conflicts, a finished cash or investment job with imported rows, including accepted investment conflicts). `?dialog=add-entry` opens the dialog on arrival, and an accompanying `?kind=` (`cash`, `bond`, `investment` or `dividend`) picks its starting tab; both are removed from the URL once the dialog closes. Import opens the cash, bond or investment wizard on `/Transactions/Import/{kind}`: a cash import first picks the currency and then follows the asynchronous job flow of 6.3, and a bond import posts all rows (any mix of bond definitions) to `bonds/import` and submits every row of each (day, bond) kept as imported to `bonds/import/resolve`, which makes those days of the bond match the file. Investment import posts mapped buys and sells to `investment/import`, polls owner-scoped job status, and submits the selected surplus row numbers for review. Each wizard shows differences by date and offers bulk and individual choices. Export is a dialog rather than a page because it starts from the page's own range and filters; it downloads one currency's cash entries or one bond's entries. For each selection it reads `cash/export/range` or `bonds/export/range`, shows that available range, bounds and trims its dates to it, and offers Export all for the whole range; a selection without entries disables both exports.

## 6.7 First run: Welcome or Dashboard

`Home` (`/`) decides what a signed-in user sees. It reads `TransactionPresenceCacheService`, which holds `HasTransactions` (whether the owner has recorded any cash, bond, investment or dividend entry, from the short-circuiting `GET api/TransactionLog/Exists/{userId}`). A cached `HasTransactions == true` renders the Dashboard at once and is refreshed in the background, so a stale value lasts one visit; that refresh never changes the page on screen, also when it fails. Anything else, a missing entry or a cached `false`, refreshes the cache first, so the first transaction a new user adds shows the Dashboard on the next visit. A transaction change published in this browser drops the entry. A failed check shows a retry alert rather than guessing.

A user without transactions gets `WelcomePage`: one row each for cash, bonds and investments, with a link that opens `/Transactions?dialog=add-entry&kind=…` and one that opens `/Transactions/Import/{kind}`. The navigation menu is the same for every user and needs no request. Assets and Liabilities show an empty state instead of their cards only when the same `Exists` request says the user has no transactions at all. With transactions, or when that request fails, the date picker and the cards stay, and each card shows its own empty or error message.

## 6.8 Guest login and sandbox lifecycle

```mermaid
sequenceDiagram
    participant B as Browser (demo entry)
    participant L as LoginController
    participant G as GuestLoginService
    participant St as GuestSessionStore (process memory)
    participant Gate as GuestPreparationGate
    participant Seed as GuestAccountSeeder
    participant Db as Per-guest InMemory AppDbContext
    participant R as GuestSessionReleaser
    participant Cl as GuestSessionCleanupService
    B->>L: POST login (guest)
    L->>G: LoginAsGuest()
    G->>St: TryReserve() → place and negative guest user id
    opt All places taken
        G->>R: ReleaseExpired()
        G->>St: TryReserve() again
    end
    alt No place, or no preparation place within the wait
        G-->>L: refusal with retry delay
        L-->>B: 503 with Retry-After
    else Place taken
        G->>Gate: TryEnter()
        G->>Seed: SeedForGuest(id) in a fresh scope pinned to the guest
        Seed->>Db: Cash stream, bonds, trades, quotes
        alt Seeding fails, is cancelled or times out
            G->>R: Release(id) → drop database, give the place back
        else Seeded
            G->>St: Activate(id)
            L-->>B: Access token with guest claim (no refresh token)
        end
    end
    loop every 5 minutes
        Cl->>R: ReleaseExpired()
        R->>Db: Drop expired sandboxes, then give their places back
    end
```

Each server instance holds a limited number of demo sessions, counted from reservation, so sessions still being prepared count. The limits are [GuestSessionOptions](../../code/FinanceManager.Api/Features/Identity/Guest/GuestSessionOptions.cs), section `GuestSessions`, validated at startup. Instances do not share the count: two instances allow twice as many sessions. A live session is never dropped to make room, and ordinary sign-in does not go through these limits. Guest ids are negative and start at a random value in every process, so a token issued before a restart does not name a later visitor's session.

A guest gets no refresh token, so a session lives as long as its access token is accepted: `JwtConfig:TokenValidityMins` plus the five minutes of clock tolerance of token validation, counted from when the token is issued. After that the token is rejected, and the place is freed by the next sign-in that finds no free place or by the sweep. A hub connection is closed when the token expires. Token validation and the guest import workers hold the session while they run, and the releaser skips a held session, so a database is not dropped under running work and recreated as an orphan. Queueing a demo import or a conflict selection does not extend the session. If the session ends before the worker starts, the job fails without opening a database. This applies to both cash and investment imports.

The meter `FinanceManager` reports `financemanager.guest.sessions`, `financemanager.guest.sessions_preparing` and `financemanager.guest.refused` (tag `reason`: `full` or `busy`). Process memory comes from the runtime instrumentation (`dotnet.process.memory.working_set`). One warning is logged when refusals start; refusals less than five minutes apart count as the same episode.

Evidence: [GuestLoginService](../../code/FinanceManager.Api/Features/Identity/Guest/GuestLoginService.cs), [GuestSessionStore](../../code/FinanceManager.Api/Features/Identity/Guest/GuestSessionStore.cs), [GuestSessionReleaser](../../code/FinanceManager.Api/Features/Identity/Guest/GuestSessionReleaser.cs). Guest data never reaches the relational database, the shared label-setter queue or user deletion; sandboxes are lost on process restart.

## 6.9 FX rate resolution

Point lookup (one date). Each resolution carries a **result** (Success · NotYetPublished · NotFound/failure) and a separate **provenance** source.

```mermaid
flowchart TB
    REQ["CurrencyExchangeService<br/>rate(from → to, date)"] --> SAME{"Same currency?"}
    SAME -->|yes| ONE["Success 1 · SameCurrency"]
    SAME -->|no| C1
    subgraph Chain["ICurrencyExchangeRateSource decorators (direct pair)"]
        C1["CachedCurrencyExchangeRateSource<br/>reuses exact successes; point lookups<br/>also reuse cached misses (15 min)<br/>hit keeps original source"] -->|not reusable| C2["StoredCurrencyExchangeRateSource<br/>ExchangeRates (direct or inverse) → Stored"]
        C2 -->|missing dates| CM["ConfirmedMissCurrencyExchangeRateSource<br/>past days with a confirmed NotFound<br/>are not requested again for 24 h"]
        CM -->|not remembered| C3["CurrencyExchangeRateProviderSource"]
        C3 --> N["NBP (PLN pairs)"] -->|no usable rate| E["ECB (EUR & crosses)"] -->|no usable rate| F["Fawaz currency API<br/>(≥ 2024-03-02)"]
        C3 -. "provider successes persisted" .-> C2
    end
    C1 --> OK{"Direct result Success<br/>or NotYetPublished?"}
    OK -->|yes| RES["Return as is<br/>(NotYetPublished carries retry time,<br/>provenance Unavailable)"]
    OK -->|"no, and from or to is USD"| DF["Return direct failure"]
    OK -->|"no, neither is USD"| USD["from → USD, then USD → to<br/>Success · DerivedViaUsd"]
    USD -->|"a leg fails"| UN["Combined failure result<br/>provenance Unavailable"]
```

Local development enables a [CSV exchange rate provider](../../code/FinanceManager.Application/Currencies/ExchangeRates/CsvCurrencyExchangeProvider.cs) ahead of the online providers. The bundled USD/PLN file under `resources/CurrencyExchangeRates` can supply rates for the requested day or carry them forward by up to five calendar days. Dates outside that window fall through to the online providers. Rates already stored in the local database still take precedence.

For a historical range, the [provider source](../../code/FinanceManager.Application/Currencies/ExchangeRates/CurrencyExchangeRateProviderSource.cs) sends each provider the unresolved dates in sequential windows of up to 60 requested dates spanning at most 180 calendar days. NBP and ECB declare that they never publish at weekends (`NeverPublishesOn`), so those days go straight to the next provider. Fawaz needs one request per day (`RequestsEachDaySeparately`), so it is asked only for the unresolved days of a window. The source finishes all windows in one load and checks for cancellation between calls. The same rule applies to each USD leg. [CurrencyRateSeries](../../code/FinanceManager.Application/Currencies/ExchangeRates/CurrencyRateSeries.cs) fills gaps such as non-publishing days after resolution. A range lookup can carry a time limit for its providers, which the subscriptions request uses; see [money flow](slices/money-flow.md#recurring-payments-and-their-currency).

A lookup without a time limit is never cut while its provider answers, however long a history takes. It is cut when a provider gives no answer for five seconds, retries included; every answer restarts that clock, and for Fawaz only the days still unanswered fail. A provider that stayed silent is then left out for every pair and request for three minutes ([RecentProviderFailures](../../code/FinanceManager.Application/Currencies/ExchangeRates/RecentProviderFailures.cs)), and one that failed several days of a window without answering any is left out for that pair. A single failing day, an ordinary not-found answer and days a provider cannot cover leave nothing behind. The chain continues with the next provider and then the usual fallbacks, so the result is the one a failed request gives. A failed point lookup stays in the memory cache for thirty seconds instead of fifteen minutes.

Evidence: [Currencies registration](../../code/FinanceManager.Application/Currencies/Registration.cs), [CurrencyExchangeService](../../code/FinanceManager.Application/Currencies/ExchangeRates/CurrencyExchangeService.cs), [provider order](../../code/FinanceManager.Infrastructure/ServiceCollectionExtension.cs). Daily FX *series* for price conversion use a separate Alpha Vantage → Twelve Data `FallbackFxDailySource`.

## 6.10 AI insights and automatic labelling

```mermaid
sequenceDiagram
    participant TI as Login / insights API
    participant IC as Insights channel
    participant IW as InsightsGenerationBackgroundService
    participant LC as Label-setter channel
    participant LW as LabelSetterBackgroundService
    participant AI as FallbackChatClient
    participant P as Configured providers (ordered fallback entries)
    participant DB as Repositories
    participant TL as Cash create / startup scan
    participant PT as LabelSetterProgressTracker
    participant H as Admin-only progress hub group
    TI->>IC: queue user id
    IC-->>IW: user id
    IW->>DB: latest insight still fresh?
    alt fresh
        IW-->>IW: skip
    else stale
        IW->>AI: generate 5 insights (bounded, label-free cash/bond rows)
        AI->>P: try entries in configured order
        P-->>AI: first non-empty response
        AI-->>IW: insights
        IW->>DB: AddRange(insights)
    end
    TL->>LC: queue (user id, entry ids)
    LC-->>LW: job (guests and id 0 skipped)
    LW->>DB: GetByIds(owner, ids)
    LW->>AI: suggest labels
    LW->>DB: AddLabels(owner) + bust cache tags
    LW->>PT: report progress per user
    PT->>H: /hubs/label-setter-progress (Admin subscribers)
```

AI output is generated, not calculated; callers treat an exhausted fallback chain as an error or empty result ([integrations](concepts/integrations.md#reliability-and-failure-behavior)).

## 6.11 Weekly price backfill

```mermaid
sequenceDiagram
    participant GH as GitHub Actions (Sat 06:00 UTC)
    participant API as PriceBackfillController
    participant Ch as Price backfill channel
    participant W as PriceBackfillBackgroundService
    participant Bf as InvestmentPriceBackfillService
    participant Ing as InvestmentPriceProvider
    participant Qi as PriceQuoteIngestionService
    participant Prov as Market providers
    GH->>API: POST api/PriceBackfill + X-Maintenance-Key (retries wake the idle app)
    API->>API: Rate limit
    alt no maintenance key configured anywhere
        API-->>GH: 404 (route looks absent)
    else key missing or matches neither stored hash nor configured break-glass key
        API-->>GH: 401
    else valid
        API->>Ch: TryQueueJob(start, end) — capacity 1, DropWrite
        API-->>GH: 202 {start, end, queued}
        Note over API,Ch: DropWrite reports success even when a full channel discards the request, so queued=true does not guarantee a new run
    end
    Ch-->>W: run (start = end − 7 days)
    W->>Bf: BackfillAsync(start, end)
    Bf->>Bf: distinct traded listing ids
    loop each listing that needs an individual check
        Bf->>Ing: EnsureQuotesAsync(listing, start, end)
        Ing->>Qi: FetchAndStoreAsync (when quotes are missing)
        Qi->>Prov: daily series by symbol priority
        Prov-->>Qi: closing prices
        Qi->>Qi: normalize + upsert PriceQuotes
    end
```

The schedule lives in [weekly-price-backfill.yml](../../.github/workflows/weekly-price-backfill.yml) because the free-tier App Service unloads when idle; an in-process timer cannot be trusted to fire. See the [maintenance skill](../../.claude/skills/fm-maintenance/SKILL.md).

The weekly update, startup stock backfill, and an administrator's [fetch of missing prices](slices/assets-pricing.md#fetching-missing-prices-again) take turns so they do not use up the limits of a source at the same time. The weekly and startup runs check saved quotes and their linked sources in bounded batches inside that turn. Listings that may need a fetch go through the existing per-listing checks in order. Later batches and coverage checked again after an earlier fetch can pick up concurrent edits.

The separate startup currency-rate backfill loads traded listings in one query after reading the distinct listing IDs. [Pair discovery](../../code/FinanceManager.Application/Backfill/Currencies/CurrencyPairDiscoveryService.cs) walks the original ID order so a provider quota still stops the run at the same point.
