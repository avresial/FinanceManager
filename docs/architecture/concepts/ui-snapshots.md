# UI Snapshots (stale-while-revalidate) vs. time-based data caching

[Architecture index](../README.md) · [Owning arc42 section](../08-crosscutting-concepts.md)

Commands in this guide run from the repository root unless an explicit `cd` is shown.

The client has two mechanisms that both persist data in browser local storage. They look similar
and are not interchangeable. Pick by asking one question: **may the API request be skipped?**

| | **UI snapshot (stale-while-revalidate)** | **Time-based data cache** |
|---|---|---|
| Type | `ISnapshotRefreshCoordinator` over `ISnapshotService` | `LocalStorageStateCacheService<TState, TRefreshContext, TCacheKey>` |
| API request | **Always** runs | **Skipped** while the cached entry is still valid |
| What is stored | The last *rendered* state of a UI surface | The last *fetched* data, with its validity window |
| Why | The surface paints instantly instead of flashing a spinner | Fewer requests for data that does not change often |
| Freshness | Refresh attempted on every visit — reconciled on a usable response; failed refresh retains stale content | Bounded by the entry's expiry rules |
| Use for | Dashboard cards, transaction lists, charts | Transaction presence (`nav-menu-cache-v2`: whether the user has any transaction, which gates Home between the Welcome page and the Dashboard), investment rate/estimate lookups |

A UI snapshot is never a source of truth. It is what the user looks at during the few hundred
milliseconds the real request takes.

## The workflow

`SnapshotRefreshCoordinator.RunAsync` performs, in order:

1. Read the snapshot stored under the request's key.
2. Map it to a rendered model and hand it to `OnSnapshotPainted` — the surface renders immediately.
   When there is no usable snapshot, `OnSnapshotMissing` runs instead (show a loading state there).
3. Run the fresh request — always, snapshot or not.
4. Compare the fresh model with the painted one using the request's `ContentComparer`.
5. Only when they differ: hand the fresh model to `OnRefreshed` and overwrite the stored snapshot.

Guarantees the coordinator makes so no caller has to re-implement them:

- **Equal data is inert.** A refresh that matches what is on screen repaints nothing and writes nothing.
- **Metadata never counts as a change.** Equality runs over the *rendered model*, so `SnapshotBase.FetchedAtUtc`
  and anything else that only lives on the snapshot cannot make an unchanged surface look changed.
- **A failed refresh is not destructive.** With a snapshot on screen the stale content stays; only a
  surface with nothing to show reports a blocking failure (`SnapshotRefreshResult.IsBlockingFailure`).
- **Storage failures are non-fatal.** An unreadable snapshot is logged, evicted, and the run continues
  as a plain load. A failed write is logged and never discards the fresh result.
- **Stale runs cannot win.** With a `RefreshVersionGate`, a run superseded by a newer one commits
  neither UI nor storage. Its failure is reported as superseded too, so it cannot overwrite the newer
  run's state. The coordinator also checks the gate after awaiting `CanPaintSnapshotAsync`,
  which lets a surface validate a matching snapshot before painting it.

## Using it

```csharp
// One gate per refreshable surface, on the component that owns the state.
private readonly RefreshVersionGate _gate = new();

var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<MySnapshot, MyModel>
{
    Key = $"my-surface:{userId}:{currencyId}",
    Gate = _gate,
    ToModel = snapshot => snapshot.ToModel(),
    FetchAsync = () => MyHttpClient.Get(userId, currencyId, start, end),
    ToSnapshot = MySnapshot.FromModel,
    OnSnapshotPainted = model => Render(model),
    OnSnapshotMissing = () => ShowSpinner(),
    OnRefreshed = model => Render(model),
});

if (result.IsBlockingFailure)
    ShowError();
```

### Keys

Scope the key to the owning user and to stable context such as currency, account id, or benchmark.
Do **not** put dates, times, or a selected date range in the key: one logical surface keeps one
snapshot that each save overwrites. Store the range inside the snapshot when the view needs to know
what produced it. A caller can then reject a snapshot whose range does not match the active user
selection, while still replacing that single stable entry after the fresh request completes.

Every snapshot also carries an explicit schema version. `LocalStorageSnapshotService` evicts a
snapshot when that version differs from the current version, making schema incompatibility an
intentional invalidation event. Age alone never invalidates a UI snapshot.

The same rule holds for the time-based cache, for a different reason: a key that moves per visit means
`GetOrRefreshAsync` never finds what the last visit wrote, so the cache never hits *and* local storage
grows an orphaned entry every time. Two guards keep that from happening:

- **Never put sub-day precision in a key.** The dates that reach one are usually clock reads — a card's
  "as of" instant, or a range end clamped to now by `DateRangeHelper` — so format them with
  `CacheKeyDate.ToSegment` and keep the exact instant on the snapshot instead. Freshness inside the day
  is the staleness check's job, not the key's.
- **Prune when the surface shows one thing at a time.** Such a cache should override
  `RetainsOnlyLatestEntry` to `true`: a write then clears every other entry under its prefix, since each
  of them — an earlier day, a currency switched away from, a previously signed-in user — is one nothing
  is displaying. Clearing the other scopes rather than only the superseded key is the point: local
  storage outlives a session, so anything left behind keeps that user's figures in the browser
  indefinitely. Leave it `false` where several entries are legitimate at once, such as one per date range
  the user can pick.

### The Transactions page: one entry, own changes, failed refreshes

These rules apply to the Transactions first-page snapshot. Top movers also reads its transaction
change marker.

- **One entry per user.** The key holds no filters, so any filtered visit (a search, a
  `?currency=` link from a distribution row, a `?label=` link, a `?from=` link) overwrites the entry, and the next
  plain visit paints nothing and does a plain load. Preset ranges are matched by name on purpose:
  "3M" paints the last 3M page even though the dates have moved, and the refresh corrects it.
- **The user's own changes.** A page stored before the user added, edited, deleted or imported
  something shows that change undone, so it is never painted. The store is an
  `ITransactionsChangedHandler`: every `TransactionDataSynchronizationService.NotifyTransactionsChangedAsync`
  deletes the stored entry and writes the change time under `transactions-changed-at:v1:{user}`,
  whether or not the page is open. Each run reads that time and rejects any stored page whose
  request started before it, so neither a reload of the app nor another tab paints a page from
  before the change, even one that a request in flight during the change saved afterwards.
- **Failed refresh.** The painted rows stay under a "Couldn't refresh" notice with Retry, and Load
  more stays disabled until a refresh succeeds, because the painted cursor may no longer match the data.

### Content equality

The default `JsonContentComparer<TModel>` treats two models as equal when they serialize
identically. Keep the model free of fields that move on every fetch — a request timestamp, a
server-generated id — or the surface repaints and rewrites storage every time. When such a field
cannot be avoided, pass a custom `IEqualityComparer<TModel>` as `ContentComparer`.

### Empty results vs. no result

`FetchAsync` returning `null` means *no usable response came back*. It is treated as a soft failure:
a painted snapshot stays on screen and storage is left alone. A surface that legitimately has **no
data** must return an *empty model* instead — an empty model compares unequal to a populated
snapshot, so it clears the UI and replaces the stored snapshot, which is what "the account now has
zero entries" should do. Returning `null` for that case would silently keep stale content visible.

**Check the HTTP client before wiring a surface up.** A client that catches its own failures and
returns an empty list makes the two cases indistinguishable: every failed request then looks like
"the user has no data", so the coordinator clears the card *and* overwrites the snapshot with
nothing — the opposite of the guarantee above, and the damage outlives the failure because the next
visit paints the empty snapshot. A client feeding a snapshot surface must throw (or return `null`)
on failure and reserve the empty list for a genuinely empty success.

### Preserving state the snapshot cannot carry

A snapshot stores rendered content only. When the API response carries more than that, such as
neighbouring-entry markers like `NextOlderEntry`, apply the *fetched object itself* on refresh and
use the model purely for equality and persistence. Rebuilding the response from the model would
silently drop those fields.

A pagination cursor can instead travel inside the model. The Transactions page stores its first page
as served, cursor included, so content equality covers the cursor as well. A painted cursor can still
be stale, so the next page is not loaded until a refresh succeeds and only ever continues from a fresh
cursor. Pages added while scrolling are never stored.

### Component structure

Data fetching and snapshot reconciliation belong in the page coordinator or a container component,
not in a reusable view component. View components should take a prepared model and render it. The
dashboard follows this shape: `Dashboard.razor.cs` resolves user and currency, runs the coordinator,
and hands finished card models down to the cards.

One page can own several surfaces without one request per surface. When a single response feeds more
than one surface, run a coordinator request per surface — separate keys, separate content equality,
so a change confined to one of them repaints and rewrites only that one — and share the response
between them (the Subscriptions page hands both runs the same lazily started fetch, and runs them
concurrently so each paints its own snapshot as soon as it is read). Splitting the snapshots must not
split the request.

The reverse case — several responses feeding **one** surface — takes one snapshot holding all of
them, and the requests run concurrently inside a single `FetchAsync`. The Assets Investments value
card does this: the value, capital and benchmark series and the cost basis behind the gain chip feed one
snapshot, so painting the chart without its cost basis would flip the readout a moment later.
Splitting the request must not split the snapshot either.

## Where it is used

| Surface | Entry point |
|---|---|
| Assets and Liabilities links in the menu and bottom bar (`wealth-links:v1:{user}`: whether the user has ever had an asset and a liability). The shell waits for the stored answer before its first paint. With none stored, the links keep their places free but hidden until the check ends. A failed check changes nothing on screen, or shows both links when nothing is stored. Every published transaction change runs the check again. | [MainLayout.razor](../../../code/FinanceManager.Components/Shared/Layout/MainLayout.razor) |
| What it could pay you (`investment-paycheck-source:v2:{user}:{currency}:{months}`) stores converted source totals, salary history and exclusions. Version 2 retires mixed-currency totals. The choice starts at 4% and stays local across refreshes. | [InvestmentPaycheckEstimatorCard.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/Assets/InvestmentPaycheckEstimatorCard.razor.cs) |
| What you keep card (`savings-rate-card:v2:{user}:{currency}:12`: 12 monthly salary, spending and invested values, scoped to user, display currency and current month; `v2` retires snapshots saved before the months carried the invested amount) | [SavingsRateCard.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/SavingsRateCard.razor.cs) |
| Dashboard overview (`dashboard-overview:v5:{user}:{currency}`) and standalone Money by label (`financial-labels:v2:{user}:{currency}`) retain month-to-date spending, label IDs and skipped currencies. The new keys retire signed label totals. Payment details load only when a row opens. | [Dashboard.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Dashboard.razor.cs) |
| Assets portfolio value and holdings (`investments-value:v4:{user}:{currency}:{benchmark}` and `investment-holdings:v4:{user}:{currency}`, scoped to the owner, with the selected dates in the snapshot; holdings `v4` replaces the trade-currency list with weekly prices and remaining costs including bonds, the value `v4` those whose benchmark restarted from the market value at the range start) | [PortfolioCardBase.cs](../../../code/FinanceManager.Components/Features/Portfolio/Components/PortfolioCardBase.cs) |
| Assets How much you invest (`monthly-investing:v1:{user}:{currency}`, matching the first of twelve displayed months, with amounts and skipped currencies). The layout ID stays `investment-rate` to preserve order, width and visibility. | [MonthlyInvestingCard.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/Assets/MonthlyInvestingCard.razor.cs) |
| Assets Investment rate (`salary-investment-rate:v1:{user}:{currency}`, matching the first of twelve displayed months, with salaries, invested amounts and skipped currencies). The layout ID is also `salary-investment-rate`, because `investment-rate` belongs to How much you invest. The old `investment-rate-card` snapshots expire unused. | [InvestmentRateCard.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/Assets/InvestmentRateCard.razor.cs) |
| Assets What you earned card (`investment-earnings:v1:{user}:{currency}`, with the selected dates in the snapshot) | [InvestmentEarningsCardContainer.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/Assets/InvestmentEarningsCardContainer.razor.cs) |
| Assets Return attribution card (`portfolio-return-attribution:{user}:{currency}`, with the selected dates in the snapshot; shares its in-flight API request with What you earned) | [PortfolioReturnAttributionCardContainer.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/Assets/PortfolioReturnAttributionCardContainer.razor.cs) |
| Assets Dividend income card (`dividend-payments:v1:{user}:{currency}`, first page only). The total must match the current UTC year and display currency. The request must have started after the last recorded transaction change. | [DividendPaymentHistory.razor.cs](../../../code/FinanceManager.Components/Features/Portfolio/Components/DividendPaymentHistory.razor.cs) |
| Assets Fund fees card (`fee-drag:v3:{user}:{currency}`, matching the as-of day; `v2` retires snapshots that stored the server analysis instead of the card's fund rows; `v3` retires those that left out funds without a price) | [FeeDragCard.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/Assets/FeeDragCard.razor.cs) |
| Liabilities cards | [LiabilitiesSnapshotStore.cs](../../../code/FinanceManager.Components/Features/Dashboard/Services/LiabilitiesSnapshotStore.cs) |
| Worth a look (`worth-a-look:v1:{user}:{currency}`) reads active limits and the latest three AI notes concurrently. Either request failing preserves the combined snapshot. Only the displayed amounts, relative progress, alert links and notes are needed, never the payments or evaluation timestamps. Note selection stays local. See [one third](screenshots/worth-a-look-third-light.png), [half](screenshots/worth-a-look-half-light.png), [full](screenshots/worth-a-look-full-dark.png) and [phone](screenshots/worth-a-look-phone-dark.png). | [WorthALookCard.razor.cs](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/WorthALookCard.razor.cs) |
| Dashboard subscriptions / transaction-log cards (`recurring-transactions:v4:{user}:{currency}`, which keeps only the active subscriptions with their charges from the start of the current month, `v4` retires snapshots saved before amounts were converted and carried their own currency; Alerts page `alerts-page:v2:{user}`; `transaction-log:v3:{user}:{count}`, where `v3` retires the compact entries saved before the card showed the Transactions page's rows; the `v2` keys retire snapshots keyed per account) | [DashboardCardsSnapshotStore.cs](../../../code/FinanceManager.Components/Features/Dashboard/Services/DashboardCardsSnapshotStore.cs) |
| Transactions page cash balance hero (`transactions-cash-balance:v1:{user}`; matches the range days and currency selection. After reading the snapshot, checks that its request started after any recorded transaction change. With several currencies, the chosen currency's chart has its own snapshot, `transactions-cash-balance-series:v1:{user}:{currency}`, under the same rules) | [TransactionCashBalanceHero.razor.cs](../../../code/FinanceManager.Components/Features/Transactions/Components/TransactionCashBalanceHero.razor.cs) |
| Transactions page Range change card (`transactions-range-change:v2:{user}`; the selection it was computed for is derived from the page's `TransactionLogQuery` to the day and stored in the snapshot so a different selection is not painted; `v2` retires snapshots saved before trade lines carried an unpriced count) | [TransactionsInsights.razor.cs](../../../code/FinanceManager.Components/Features/Transactions/Insights/Components/TransactionsInsights.razor.cs) |
| Transactions page bonds or investments value hero (`transactions-holdings-value:v3:{user}:{kind}`; matches the kind, range days and currency selection; `v3` retires snapshots whose benchmark restarted from the market value at the range start. After reading the snapshot, checks that its request started after any recorded transaction change) | [TransactionHoldingsValueHero.razor.cs](../../../code/FinanceManager.Components/Features/Transactions/Components/TransactionHoldingsValueHero.razor.cs) |
| Transactions page Asset appreciation card (`transactions-asset-appreciation:v1:{user}:{kind}`; the snapshot matches the selected end day and currencies; a later end on the same day reloads the card while the matching snapshot stays painted) | [AssetAppreciationCard.razor.cs](../../../code/FinanceManager.Components/Features/Transactions/Insights/Components/AssetAppreciationCard.razor.cs) |
| Transactions page Top movers card (`transactions-top-movers:v2:{user}`; matches normalized filters and range days, allowing reuse on a later visit for presets that end at the current time. Paints only into an empty card. After reading the snapshot, checks that its request started after any recorded transaction change. The insights host survives the column/drawer switch.) | [TransactionsInsights.razor.cs](../../../code/FinanceManager.Components/Features/Transactions/Insights/Components/TransactionsInsights.razor.cs) |
| Subscriptions page cost summary (`subscriptions-summary:v2:{user}:{currency}`), and the subscriptions behind its calendar and payments list (`subscriptions-list:v4:{user}:{currency}`); the new versions retire snapshots saved before amounts were converted and carried their own currency. The shown month is built in the browser, so changing it sends no request | [SubscriptionsSnapshotStore.cs](../../../code/FinanceManager.Components/Features/Labels/Services/SubscriptionsSnapshotStore.cs) |
| Transactions page first feed page (`transactions-first-page:v1:{user}`; the range preset or custom days, kinds, currencies, direction, labels and search are stored as the snapshot's scope, and a snapshot of another scope is not painted; deleted, and older pages refused, when the session publishes a transaction change; with nothing painted, the skeleton appears only after 1 s; see [the Transactions page rules](#the-transactions-page-one-entry-own-changes-failed-refreshes)) | [TransactionsSnapshotStore.cs](../../../code/FinanceManager.Components/Features/Transactions/Shared/Services/TransactionsSnapshotStore.cs) |

`SubscriptionsSnapshotStore` shows the recommended shape for a surface with several callers: a thin
feature-level wrapper that owns the key shape and the snapshot↔model mapping, leaving the workflow
to the coordinator. Follow-up card and chart migrations should add a similar wrapper rather than
re-implementing the orchestration.

## Retiring a stored shape

Change a key's `:vN` segment when its stored model changes shape or meaning, as `nav-menu-cache-v2` did
when the account list left the nav menu snapshot, and as the dashboard overview and the assets and
liabilities distribution keys moved to `:v3` when their account-named fields were renamed (#1174).
Do **not** bump `SnapshotBase.CurrentSchemaVersion` for one surface: `DashboardCardVisibilityService`
keeps users' hidden-card, card-order and card-width choices in the same store, so a global bump would reset
them. Orphaned
`ui-snapshot:account-*` keys of the removed account screens are left to the browser; they are small
and never read again.

## Card layout preferences

[DashboardCardGrid](../../../code/FinanceManager.Components/Features/Dashboard/Components/DashboardCardGrid.razor)
shares the existing arrangement algorithm, 390px card height, fillers, and arrange mode across
Dashboard, Assets, and Liabilities. Page components supply card definitions in their default order and the
rendering; their data loading and refresh coordinators remain responsible for the card content. Empty-card
rules are a page callback, independent of explicit hidden preferences.

In arrange mode each card shrinks to a tile that can be dragged, moved with the arrow keys, given a width, or hidden. The
component owns the order and the row layout;
[its script](../../../code/FinanceManager.Components/Features/Dashboard/Components/DashboardCardGrid.razor.js)
reports which card takes which place and animates the outcome.
[DashboardCardSlot](../../../code/FinanceManager.Components/Features/Dashboard/Components/DashboardCardSlot.razor)
keeps the cards mounted but hidden meanwhile, so leaving the mode neither re-fetches nor rebuilds them, and a
card brought back in the mode mounts only once it is visible.

A card is on Auto until the user chooses one of the widths its definition offers in `Widths`. On Auto the
page picks the width from the card's `LargeSpan` range. A chosen width is exact from 1280px up: it enters
[DashboardCardLayout](../../../code/FinanceManager.Components/Features/Dashboard/Models/DashboardCardLayout.cs)
as a range of one width, and cards on Auto fill around it. From 960px, where no card is narrower than half,
one third becomes half, and two thirds becomes half unless the card has the row to itself. Phones show one
card per row and no width choice.

[DashboardCardVisibilityService](../../../code/FinanceManager.Components/Features/Dashboard/Services/DashboardCardVisibilityService.cs)
persists the hidden ids, the card order and the chosen widths separately for each page and user. Dashboard retains
`dashboard-card-visibility:{userId}` for existing preferences; Assets and Liabilities use
`dashboard-card-visibility:{page}:{userId}`. The saved order lists every card, hidden ones included; a card
it does not know, such as one added in a later release, follows its default predecessor. A saved width
the card no longer offers counts as Auto.
[DashboardCardReplacements](../../../code/FinanceManager.Components/Features/Dashboard/Models/DashboardCardReplacements.cs)
lists the ids of removed cards by the card that replaced them: the new card takes the place of the first one, with
the first width chosen for one of them, and is hidden only when all of them were. For example, `worth-a-look` replaces `insights` and `financial-alerts`. These are browser
preferences rather than fetched data: there is no API refresh or date/currency scope.

## Deferred card mounting

Dashboard wraps each card in
[LazyMount](../../../code/FinanceManager.Components/Shared/Components/LazyMount.razor.cs), which shows a
390px skeleton until the card comes within 200px of the viewport, then renders it and keeps it. A card's
snapshot paint and refresh therefore start when it is first revealed, not when the page opens. The overview
request still runs once on page load; cards fed by it receive the current model when they mount. Mounting
every card at once cost several seconds of blocked main thread on slow devices, mostly first-time chart setup.

The 200px margin applies at phone widths too. The cash-flow forecast reserves at least its placeholder
height while loading so its chart can appear without first collapsing the row. Time-series cards draw
without animation, so a saved card never replays an entrance. The dashboard maps card models when it accepts an overview,
and the net worth card reuses its prepared series on subsequent renders with the same model.

Full-page screenshots in `scripts/Screenshot.cs` scroll each placeholder into view before capturing.
