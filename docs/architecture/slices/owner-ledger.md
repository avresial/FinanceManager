# Owner ledger

[Architecture index](../README.md) · [Slices](README.md) · [5. Building blocks](../05-building-block-view.md) · [ADR 0008](../decisions/0008-owner-keyed-transaction-ledger.md)

**Answers:** what has this owner recorded, and what is each of their positions at a given instant?

## In one picture

```mermaid
flowchart LR
    U(("Owner<br/>UserId from the principal"))
    subgraph Ledgers["Four owner-keyed records (no account in between)"]
        direction TB
        C["Cash entries<br/>partition: (UserId, CurrencyId)<br/>signed ValueChange"]
        B["Bond entries<br/>partition: (UserId, BondDetailsId)<br/>signed unit change"]
        T["Investment trades<br/>per listing · Buy/Sell · qty · price · fee"]
        D["Dividend payments<br/>received cash, separate record"]
    end
    U --> C & B & T & D
    C -->|"Σ ValueChange"| PC["Cash position per currency<br/>> 0 asset · < 0 liability"]
    B -->|"Σ units"| PB["Bond position per definition"]
    T -->|"Σ signed qty"| PT["Holding per listing<br/>(see portfolio slice)"]
```

Nothing stores a running balance: every position is a sum over a partition, computed when read. The Transactions feed's balance and position after each row are computed the same way, so a back-dated edit moves every later value. Trades and dividends are valued in [portfolio valuation and returns](portfolio-valuation.md).

## How it works

### Write path: cash and bond entries

```mermaid
sequenceDiagram
    participant UI as Transactions page / form
    participant C as Cash or bond controller
    participant TR as Transaction rules
    participant R as Repository via cache decorator
    participant H as Side effects
    UI->>C: POST / PUT / DELETE (no owner in body or route)
    C->>C: owner = principal id (0 rejected, negative guest ids valid)
    C->>C: validate dates, text, labels, currency or bond definition
    opt cash create or update
        C->>TR: apply owner's rules (may set labels) before saving
    end
    C->>R: Add / UpdateByOwner / DeleteByOwner
    alt row missing or owned by someone else
        R-->>C: not found
        C-->>UI: 404 (same answer for both)
    else written
        R->>R: write, then invalidate dash:u{id} + global:u{id}<br/>(in finally: also on failure)
        opt cash create, non-guest, still unlabelled, description or contractor set
            C->>H: queue entry for AI labelling
        end
        C->>H: evaluate the owner's financial alerts
        C-->>UI: create/update → 200 + persisted row read back by id<br/>delete → 204
    end
```

### Write path: trades and dividends

```mermaid
flowchart LR
    subgraph Trades["api/transactions/investment"]
        TP["POST"] -->|"transactionService.AddOwnerAsync<br/>(invalidates owner caches),<br/>evaluate alerts"| T201["201 Created"]
        TU["PUT / DELETE"] -->|"repository, then<br/>cacheInvalidator.InvalidateUser,<br/>evaluate alerts"| T204["204"]
    end
    subgraph Dividends["api/dividends"]
        DP["POST"] --> D200["200 + new id"]
        DU["PUT / DELETE"] --> D204["204 · KeyNotFound → 404"]
    end
    Dividends -.- NC["dividends: no cache invalidation, no rules, no alerts"]
```

### Read path: positions and daily series

```mermaid
flowchart LR
    Q1["GetPositions(owner, instant)"] --> P["Pooled balance per partition<br/>+ latest posting and increase dates"]
    Q2["GetValueRange(owner, start, end)"] --> RG["Opening balance before start<br/>+ ordered entries inside"]
    RG --> W["OwnerLedgerWalk<br/>prefix sums per partition,<br/>binary search per instant"]
    W --> S1["Daily balance series"]
    W --> S2["Net worth / assets / liabilities series"]
    W --> S3["Cash-flow forecast · bond valuation walk"]
    P --> NOW["Current balances · net worth · distributions"]
```

Two plain no-tracking queries run sequentially on the request's DbContext; there is no position cache.

The Transactions page asks [the bond controller](../../../code/FinanceManager.Api/Features/Transactions/Bonds/Controllers/BondTransactionsController.cs) for the owner's current `matured-holdings`, independent of the visible dates and page. [MaturedBondHoldingsService](../../../code/FinanceManager.Application/Transactions/Bonds/Details/MaturedBondHoldingsService.cs) checks positive balances against the last `UntilDate` in each bond's interest schedule. The end of issuance can precede that date by years. An unknown or incomplete schedule yields no hint. The shortcut fills in a sale for the remaining units on the maturity date. Only saving the form writes a bond entry. Cash is recorded separately.

### Transaction history

```mermaid
flowchart LR
    subgraph Streams["Selected streams, read one after another"]
        CS["Cash"] --- BS["Bonds"] --- IS["Investments"] --- DS["Dividends"]
    end
    F["Filters per stream:<br/>range · cursor · currencies · search<br/>direction · labels (dividends: none)"] --> Streams
    Streams -->|"pageSize + 1 rows each,<br/>after the cursor"| M["Merge: time desc → entry id → kind<br/>(cash · bond · investment · dividend)"]
    M --> RT["ItemsPage only: BalanceAfter (cash) /<br/>PositionAfter (bond) for returned rows,<br/>computed on read, unaffected by filters"]
    RT --> PG["Page + cursor<br/>(cursorDate, cursorKind, cursorEntryId)"]
```

The full request sequence, including price recovery, is in [§6.6](../06-runtime-view.md#66-transaction-history).

### User deletion

```mermaid
flowchart TB
    RU["UserRepository.RemoveUser"] --> PRV{"Provider"}
    PRV -->|relational| TX["Execution strategy → one database transaction"]
    TX --> CL["Clear bond-label shadow FK<br/>(BondAccountEntryEntryId)"]
    CL --> DEL["ExecuteDelete per owned set"]
    PRV -->|InMemory| LD["RemoveUserTracked:<br/>load owned rows, clear their labels"]
    LD --> RM["Remove rows · one SaveChanges"]
    DEL & RM --> SETS["Owned sets: bond and cash entries · trades · dividends ·<br/>alerts · insights · rules · subscriptions ·<br/>refresh and reset tokens · user"]
    SETS --> KEEP["Kept on purpose: labels, ActiveUsers, GiftCodes"]
    G["Guest"] -.->|"never reaches this path"| DROP["Drop whole in-memory sandbox"]
```

## Rules that must hold

| # | Rule | Enforced in |
| --- | --- | --- |
| L1 | The owner always comes from the authenticated principal, never from a route or body | owner controllers, readers |
| L2 | A missing id and another user's id both answer `404` | owner controllers |
| L3 | Entries store signed changes; balances are derived, never stored | [ILedgerEntry.cs](../../../code/FinanceManager.Domain/Transactions/Shared/ILedgerEntry.cs) |
| L4 | A cash entry needs an explicit currency on create (no PLN default) and keeps it on update | [CashTransactionsController.cs](../../../code/FinanceManager.Api/Features/Transactions/Cash/Controllers/CashTransactionsController.cs) |
| L5 | Equal posting timestamps are ordered by entry id; ranges are inclusive and UTC | readers, [OwnerLedgerWalk.cs](../../../code/FinanceManager.Domain/Transactions/Shared/OwnerLedgerWalk.cs) |
| L6 | Omitted `LabelIds` keep labels on update; an empty list clears them | owner controllers |
| L7 | Cash, bond and trade write attempts (including failed ones) invalidate the owner's `dash:u{id}` and `global:u{id}` cache tags; dividend writes do not | [CachedTransactionEntryRepository.cs](../../../code/FinanceManager.Infrastructure/Features/Transactions/Shared/Repositories/CachedTransactionEntryRepository.cs), trade controller |
| L8 | Deleting a user removes every owned set (in one transaction on relational providers); the model-driven test `EveryTableWithAUserKey_IsDeletedByRemoveUser_OrExplicitlyKept` fails when a user-keyed table is neither deleted nor on its explicit keep list | [UserDeletionTests.cs](../../../code/FinanceManager.Tests.Integration/Repositories/UserDeletionTests.cs) |
| L9 | Owned ledger rows have no foreign key to the user | EF configurations |

## Edge cases

| Situation | Behaviour |
| --- | --- |
| A cash or bond entry changes date, partition or signed amount while history loads | Its running total stays blank until refresh. Unchanged rows still show their totals. |
| Net cash in one currency below zero | Counted as a liability in that currency; nets against same-currency cash only |
| Bond definition used by any transaction | Deleting it from the catalog is refused with `409`. A foreign key guarantees it, also for a first transaction saved at the same moment: either the deletion gets the `409`, or the transaction gets `400`. The check and the deletion are one serializable step, as is every change to a definition; the loser of two that collide gets `409` too. Every write to a stored definition also names the `version` it was read with (query parameter, `400` without it) and gets `409` when the definition or its rates have changed since. The [version](../../../code/FinanceManager.Domain/Transactions/Bonds/Entities/BondDetails.cs) covers the content and a stored revision. The [repository](../../../code/FinanceManager.Infrastructure/Features/Transactions/Bonds/Repositories/BondDetailsRepository.cs) advances the revision in the same transaction for every edit, including rate changes and Undo. If a timed-out request arrives after a successful retry and Undo, its old version still gets `409`. |
| Bond definition deleted before that check existed | The entry is kept, and stays valid on edit while its definition is unchanged. The [migration](../operations/migrations.md#bond-foreign-key-1371) leaves such rows out of the foreign key |
| Import commits after the user is deleted | Leaves orphan rows, because owned rows have no FK |
| Guest owner (negative id) | Valid owner; data lives only in the in-memory sandbox |
| Old `/AccountDetails/{id}` style URL | `LegacyRouteRedirect` sends it to Transactions |

## Code map

| Layer | Where |
| --- | --- |
| Components | `Features/Transactions` (page, forms, dialogs, typed clients `CashTransactionsHttpClient`, `BondTransactionsHttpClient`, `InvestmentTradesHttpClient`) |
| Api | `Features/Transactions/{Cash,Bonds,Investments}/Controllers`, `Features/Portfolio/Dividends`, `Features/Dashboard/Controllers/TransactionLogController.cs` |
| Contracts | `Transactions` (owner requests), `Dashboard` (transaction log DTOs) |
| Application | `Transactions/*`, `Dashboard/TransactionLogService.cs`, `Dashboard/TransactionTopMoversService.cs`, `Dashboard/TransactionDailyValuesService.cs` |
| Domain | `Transactions/{Cash,Bonds,Investments,Shared}` |
| Infrastructure | `Features/Transactions/*/Repositories`, `Features/Transactions/Shared` (cache decorator, timestamps, running totals) |

## Tests that prove it

- [BondDetailsControllerTests](../../../code/FinanceManager.Tests.Integration/Features/Transactions/Bonds/Controllers/BondDetailsControllerTests.cs) delays a write through retry and Undo. [AddBondRevisionMigrationTests](../../../code/FinanceManager.Tests.Integration/Repositories/AddBondRevisionMigrationTests.cs) checks existing bonds on both database providers.
- Owner APIs: `CashTransactionsControllerTests`, `BondTransactionsControllerTests`, `OwnerInvestmentTradesControllerTests`, `OwnerDividendsControllerTests` (Tests.Integration).
- Positions and walk: `OwnerLedgerWalkTests` (Tests.Unit/Domain), `SqliteOwnerLedgerReadTests`, `SqliteOwnerEntryRepositoryTests`, `OwnerEntryPostingTimeTests`.
- History: `TransactionLogServiceTests`, `TransactionLogPagingTests`, `TransactionLogSearchTests`, `TransactionLogHasAnyTests`, [OwnerRunningTotalsTests](../../../code/FinanceManager.Tests.Integration/Repositories/OwnerRunningTotalsTests.cs).
- Top movers: `TransactionTopMoversServiceTests`, `TransactionLogControllerTopMoversTests`, `TransactionLogTopMoversTests`, and `TransactionLogSearchTests.TopMoversRankEachCurrencyByValueInTheDatabase` on every provider.
- Daily values: `TransactionDailyValuesServiceTests`, `InvestmentDailyValuesTests`, `TransactionDailyValuesTests`; their chart: `TransactionValueHeroTests`, `TransactionValueChartTests`, `TransactionValueChartModelTests`.
- Deletion: `UserDeletionTests`.

## Detailed rules

### Owner-scoped cash and bond entries

[CashTransactionsController](../../../code/FinanceManager.Api/Features/Transactions/Cash/Controllers/CashTransactionsController.cs) (`api/transactions/cash`) and [BondTransactionsController](../../../code/FinanceManager.Api/Features/Transactions/Bonds/Controllers/BondTransactionsController.cs) (`api/transactions/bonds`) create, edit, delete, import and export the caller's cash and bond entries without an account. The owner comes from the principal (zero is rejected, negative guest ids are valid); a missing id, another user's id and another user's import job are all `404`. A cash entry belongs to one currency, chosen explicitly on create (an omitted currency is rejected, not defaulted to PLN, id 0) and kept on update. A bond entry belongs to one bond definition, which an edit may change; an unchanged definition stays valid even if its catalog record is gone. Entries store signed deltas (`ValueChange`). Cash and bond requests carry optional `LabelIds`: omitted keeps the labels on update (none on create), an empty list clears them. Cash create and update run the owner's transaction rules. Responses are the persisted row read back by its generated id as the existing `CurrencyTransactionLogItemDto` / `BondTransactionLogItemDto`. The request contracts stay free of Domain, so date range, text length and label rules are applied at the controller.

The Transactions page is the write surface for these routes. `TransactionsPageActions`, `AddTransactionDialog`, `TransactionsExportDialog` and `TransactionsImportPage` live in `Components/Features/Transactions`; the typed clients `CashTransactionsHttpClient`, `BondTransactionsHttpClient` and `InvestmentTradesHttpClient` call the owner routes. The entry forms, rows and import wizards only know the owner routes: they take no account, and the import wizards return to Transactions. The investment wizard calls both CSV header mapping endpoints with `?investment=true`; the shared `CsvHeaderMappings` store scopes those field names with the `Investment.` prefix. `InvestmentTransactionFormBody` holds the trade fields and save flow, and `InvestmentTransactionForm` wraps it in a dialog frame. `AddTransactionDialog` mounts a form, and so loads its data, when its kind is first chosen. The form then stays mounted but hidden, so switching between kinds keeps what was typed; closing the dialog drops every form. The kind cannot change and the dialog cannot close while a form is saving, so a hidden form never has a save in flight. The account screens (list, details, add, manage, import, export) and the Accounts section of the navigation menu are gone; the old `/AccountDetails/{id}`, `/ManageAccount/{id}`, `/Import/{id}`, `/Export/{id}` and `/AddAccount` URLs only reach the `LegacyRouteRedirect` page, which sends them to Transactions.

Cash add and edit show an unsigned amount with Spent / Received, and bond forms use Redeemed / Bought with unsigned units. These choices convert to the existing signed delta before submitting, so cash rules and automatic labelling still receive the stored sign. Cash edit shows its existing currency as read-only. Descriptions take 512 characters, the limit the owner routes enforce.

The add, edit and export dialogs share `TransactionDialogFrame`: heading, close button, Escape and focus trap. On opening it calls `financeManager.openTransactionDialog`, which focuses the field marked `data-initial-focus` unless the device is touch-only, and keeps the dialog inside the visual viewport while an on-screen keyboard is open. `closeTransactionDialog` ends its listeners when the dialog closes.

The repositories add `GetByOwner` (one entry, or a partition's date stream, both over `UserId`), `UpdateByOwner` and `DeleteByOwner`; the owner never comes from the entry passed in. Both also take a batch: the cash `UpdateByOwner` saves the whole batch at once, which is how applying rules to the existing history writes each page of 200 entries. `GetEntriesCountPerUser` counts a user's own rows. Import comparison rules are in [imports](imports.md#detailed-rules).

Investment transactions share the global financial-label catalog through the `InvestmentTransactionFinancialLabel` many-to-many table. Currency and bond mappings remain separate. Investment history loads labels with split queries; spending analytics and transaction rules remain currency-scoped.

### Bond balance review

In **Transactions → Bonds**, **Review bond balances** loads `GET api/transactions/bonds/redemption-candidates` on demand. The report checks all of the signed-in owner's bond entries in posting and entry ID order, across all dates. [BondRedemptionCandidate](../../../code/FinanceManager.Domain/Transactions/Bonds/Valuation/BondRedemptionCandidate.cs) considers only a final sale from a positive balance, with no earlier oversale since the last exact close. It excludes exact closes, future sales and corrections outside the column's precision. A two-decimal entry could have rounded by up to 0.005 units, so the largest reported difference is 0.005 times the number of entries since that close, including the final sale.

A small balance can be genuine. Viewing the report or cancelling leaves the ledger alone. When the owner confirms a full redemption, `POST api/transactions/bonds/{entryId}/confirm-full-redemption` supplies the reviewed bond, sale date, recorded quantity and signed residual. The [repository](../../../code/FinanceManager.Infrastructure/Features/Transactions/Bonds/Repositories/BondRedemptionRepository.cs) rechecks the owner and current position in a serializable transaction on relational databases. A stale proposal returns HTTP 409. The server alone computes the new quantity, preserving the sale's date, labels, description and all cash entries. For example, two purchases of 0.34 units and a sale of 0.67 leave 0.01 units. Confirming a full redemption changes the sale to 0.68 units. A shortfall reduces the recorded sale instead.

### Owner-scoped trades and dividends

[OwnerInvestmentTradesController](../../../code/FinanceManager.Api/Features/Transactions/Investments/Controllers/OwnerInvestmentTradesController.cs) (`api/transactions/investment`) and [OwnerDividendsController](../../../code/FinanceManager.Api/Features/Portfolio/Dividends/Controllers/OwnerDividendsController.cs) (`api/dividends`) serve the caller's trades and dividend payments without an account. They take the owner from the principal (zero is rejected, negative guest ids are valid), never from the route or body, and answer `404` for a missing id and for another user's id alike. Trades and dividends are read and written by owner. Instrument discovery, listing metadata and listing prices use `api/investments/instruments`. Import behaviour is in [imports](imports.md).

### History readers and positions

[Cash](../../../code/FinanceManager.Domain/Transactions/Cash/Repositories/ICashTransactionReader.cs), [bond](../../../code/FinanceManager.Domain/Transactions/Bonds/Repositories/IBondTransactionReader.cs) and [investment](../../../code/FinanceManager.Domain/Transactions/Investments/Repositories/IInvestmentTransactionRepository.cs) history readers scope each query to the authenticated owner. Cash requires a known currency ID, including zero. Optional reference metadata can be absent. Each stream applies the inclusive UTC range, cursor, currencies, text search, direction and labels before its limit. Cash and bonds have owner/date/entry indexes. The cash and bond readers also answer `GetPositions` and `GetValueRange`, the pooled balance per currency or bond definition at an instant or over a range, which feed net worth, assets, liabilities and balances; `IInvestmentValuationService` values the owner's pooled holdings per listing (`GetUserValueByListingAsync`) and per day (`GetUserValueSeriesAsync`) through `IInvestmentTransactionRepository.GetValuationInputsByUser`. The valuation API (`api/InvestmentValuation/...`), the typed client, the MCP `get_investment_portfolio` tool, the admin total, the investment paycheck estimate, the capital and benchmark series, unrealized gain/loss and the per-trade valuations on the Transactions page all read that pool for the authenticated user; `TransactionValuations` requires 1 to 200 transaction ids per request. Unrealized gain/loss pools every trade of a listing into one weighted-average cost and every entry of a bond into one position. The portfolio-return services (MWR, TWR, attribution), ETF fee drag and diversification read the same owner pool: trades through `GetCapitalFlowInputsByUser`, `GetValuationInputsByUser` and `GetHoldingsByUserAsOf`, bonds through `OwnerLedgerWalk.ForBonds` over `IBondTransactionReader.GetValueRange` priced by `PooledBondValuation` (each remaining purchase lot keeps its interest and entries posted during the end date count), cash and bond holdings through `GetPositions`.

For an opening or point-in-time bond balance, one additional query fetches dated purchases for all positive positions with multiple buys, scoped to the same owner and cutoff. The walk shares the purchase history between consecutive positions. A FIFO sale leaves the newest units, so `RemainingLots` walks purchases backwards until it covers the balance. Each purchase keeps a separate accrual calculation, including purchases on the same day.

Cash and bond entries implement `ILedgerEntry` for owner, identifier, posting date and signed change. Balances are derived from the owner’s transactions. [ADR 0008](../decisions/0008-owner-keyed-transaction-ledger.md).

### Transaction log

[TransactionLogService](../../../code/FinanceManager.Application/Dashboard/TransactionLogService.cs) reads the selected streams sequentially on one scoped DbContext. It orders events by descending timestamp and entry ID, then by cash, bond, investment and dividend for exact ties. The [Transactions page](../../../code/FinanceManager.Components/Features/Transactions/Components/Pages/TransactionsPage.razor) requests `ItemsPage/{userId}` with a range, page size, optional search, repeated `kinds`, `currencies` and `labels`, an optional `direction` (`In` or `Out`), and an optional `(cursorDate, cursorKind, cursorEntryId)` continuation. Cash and bonds filter by the sign of amount and units change respectively, with zero matching neither direction. Trades count sales as `In` and purchases as `Out`. Dividends count as `In` because they record cash received. The dashboard's [Transaction log card](../../../code/FinanceManager.Components/Features/Dashboard/Components/Cards/TransactionLogCard.razor) reads the same endpoint for the newest entries whatever their date (`TransactionLogQuery.Latest`), future-dated ones included. It sends `recoverPrices=false`: by default `ItemsPage` recovers and saves missing trade prices before answering, which can wait for an external price provider, and Home must not. Such a trade shows as unpriced on the card until another read recovers it. Each selected stream reads one extra row to detect a next page. Trade and dividend payment dates are UTC midnight. Cash and bond payloads carry deltas and labels, plus `BalanceAfter` (cash) and `PositionAfter` (bond units): the pooled `SUM(ValueChange)` of the entry's currency or bond definition over every owner entry ordered at or before it (posting date, then entry id). Only `ItemsPage` asks for them (`TransactionLogQuery.IncludeRunningTotals`); the MCP tools and other callers skip the reads. The service reads them for the returned rows only, through `GetBalancesAfter` / `GetPositionsAfter`: each partition uses a prefix sum and an ordered walk. PostgreSQL probes at most 257 rows and sums disjoint ranges in SQL when the span exceeds 256 rows. Each total carries the posting date, partition ID and signed change read with it. If any differs from the selected entry, the page leaves that total blank until refresh. Filters and cursor pages never change them. Investment payloads carry trade details. Dividend payloads carry the recorded payment (holding, ticker, cash received, payout currency, notes) and no running total; [the dividend repository](../../../code/FinanceManager.Domain/Portfolio/Dividends/Repositories/IDividendPaymentRepository.cs) answers the same range, cursor, currency, direction and search query (ticker, holding name, notes) on its owner/date/id index. Payments stay outside balances, so the feed shows them without a cash entry. The JSON discriminators are `currency`, `bond`, `investment` and `dividend`. `GET api/TransactionLog/Exists/{userId}` answers whether the owner has any cash, bond, investment or dividend record, probing each source with a short-circuiting existence query (no history is read); Home and the navigation state use it to choose between Welcome and the dashboard. `GET api/TransactionLog/Currencies/{userId}` returns the distinct currencies of the owner's own cash, bond, investment and dividend entries, without minor quote units such as GBX, for the page's currency filter; readers normalize requested currency codes themselves and return nothing for a non-positive `Take`.

A label filter keeps cash, bond and trade entries carrying any of the selected labels. Dividend payments have no labels and are excluded while any label is selected (as well as when `direction=Out`). Labels match case-insensitively and ignore surrounding spaces, with at most 100 names of up to 200 characters. Text search also matches label names on cash, bond and trade entries. Labels are a shared catalog without an owner, so the owner scope comes from the entries, never from the label: `GET api/TransactionLog/Labels/{userId}` returns the distinct names (trimmed, case-insensitive, sorted) of the labels on the owner's own cash, bond and trade entries, and the page offers only those, plus any `?label=` value so it can be unticked.

The page and the card share their presentation: [`TransactionDayGroup.Build`](../../../code/FinanceManager.Components/Features/Dashboard/Models/TransactionDayGroup.cs) groups entries by day, [`TransactionHistoryDayGroupCard`](../../../code/FinanceManager.Components/Features/Dashboard/Components/TransactionHistoryDayGroupCard.razor) draws the header and rows, [`TransactionRowEnrichment`](../../../code/FinanceManager.Components/Features/Dashboard/Services/TransactionRowEnrichment.cs) loads bond details and trade valuations after the rows are shown, and `TransactionTrendScope` loads a balance trend when a row is opened. The card sets `ReadOnly`, which leaves out edit and delete, and `FitsContainer`, which lets the day header follow the card's width instead of the window's. When more entries exist, the card's last day may be cut off, so its header counts only the loaded entries. Amounts keep the entry's own currency or units; no FX conversion is performed.

`GET api/TransactionLog/RangeChange/{userId}` shares filter binding and owner history queries with `ItemsPage`. It counts and sums the whole filtered selection by kind and currency using `GetRangeTotals` or `GetRangeTotalsByUser`. Bond entries share one line in units. Dividends contribute cash received in their payout currency. Trade lines carry `UnpricedCount` so the card can flag incomplete totals. A zero-priced trade contributes its fee only. Summing the monetary lines in each currency and the bond units reconciles with the feed's unrounded day nets when both use the same stored prices.

`GET api/TransactionLog/Days/{userId}` takes the same filters and returns the distinct UTC days, ascending, that have at least one matching transaction, read with `GetDays` / `GetDaysByUser` as one distinct query per selected kind. The page asks for them each time its custom range picker opens, for all history up to now, and marks those days with a dot. A failed request leaves the picker without marks.

`GET api/TransactionLog/TopMovers/{userId}` shares the same filter binding and returns the five largest inflows and outflows of the whole filtered selection for the Top movers card. [TransactionTopMoversService](../../../code/FinanceManager.Application/Dashboard/TransactionTopMoversService.cs) asks each selected reader (`GetTopMovers` / `GetTopMoversByUser`) for the five largest positive and negative values per currency, ranked in the database. Cash and dividends use the amount, trades their cash impact in the trade currency, and bonds units times the definition's `UnitValue` in the bond's currency (entries whose definition is missing are skipped). Dividends are only inflows. A priced sale qualifies as an inflow when its net cash impact is positive, and a priced purchase qualifies as an outflow when its impact is negative. Unpriced trades are excluded and counted in `UnpricedTrades`. The service then converts each currency once to the owner's preferred currency (PLN when unset) at the latest rate in the seven days up to the range end, or up to now when the range ends in the future. A minor quote unit (GBX, ZAC, ILA) uses a hundredth of its major currency's rate and keeps its native amount; a preferred minor unit is priced through its major currency the same way, so GBP converts to GBX at 100 without a published quote. One positive rate per currency keeps each currency's order, so the per-currency candidates always contain the overall top five. Entries in a currency without a rate are left out and the currency is returned in `UnrankedCurrencies`. The response keeps native amounts, with bonds in units.

`GET api/TransactionLog/DailyValues/{userId}` returns one point per day with cash, cash owed, bonds, investments and their total, plus the end of the day before the range, which every change is measured from. [TransactionDailyValuesService](../../../code/FinanceManager.Application/Dashboard/TransactionDailyValuesService.cs) accepts any selection of kinds and currencies; dividends count as investments, and search, direction and labels never change a balance. A range can cover at most 100 years.

- **Cutoff.** Every kind stops at the end of today (UTC), like Dashboard net worth. Cash is carried forward over days without activity.
- **Currency.** One currency, picked or the only one among the values, keeps its original amounts. Otherwise every value is converted to the preferred currency (PLN when unset) at that day's rate, and `ConvertedCurrencies` names them. Investment purchase cost, used for holdings without a price and for capital, is converted at the trade-date rates instead, as in net worth and the Portfolio capital line. All parts share one `MoneyFlowRateCache` range that starts seven days before the first value. The last known rate is carried forward, and a later rate is never used for an earlier day.
- **Cash owed** sums the currencies below zero on that day, so it is zero or negative.
- **Left out.** A day is `IsPartial` when a currency without a rate or a holding without a price or known purchase cost is missing from it. `MissingCurrencies` and `MissingHoldings` name them. A part is null when something was held but none of it could be valued, and zero when nothing was held.
- **Rounding.** Each part is rounded to two decimals and the total is their sum. Net worth rounds the sum instead, so the two can differ by 0.02.
- **One kind.** Bonds and investments alone also carry capital, and investments the benchmark, from the [holdings value read](portfolio-valuation.md).

### User deletion

`UserRepository.RemoveUser` deletes a user and everything they own: cash and bond entries, trades and dividends by owner key, alerts, insights, rules, subscriptions, refresh and reset tokens and the user row. Labels themselves stay, as do the audit tables (`ActiveUsers`, `GiftCodes`). The per-table queries are defined once. On relational providers they run inside one transaction under the execution strategy: the bond-label shadow foreign key is cleared first, then each set is removed with `ExecuteDelete`. On the in-memory provider the owned rows are loaded, their label collections cleared, and everything is removed with one `SaveChanges`. A model-driven test fails when a table with a user key is neither deleted nor listed as kept. Owned rows have no foreign key to the user, so an import committing after the delete leaves orphans. Guest sandboxes drop their whole in-memory database and never reach this delete. The guest seeders write owned rows directly (no account): one pooled PLN cash stream with a monthly loan repayment but no disbursement, bond entries and trades, and Home opens the dashboard when the owner has any transaction.

[UsersService](../../../code/FinanceManager.Application/Identity/Users/UsersService.cs) decides whether an administrator may be removed or demoted. It refuses when the target is the last administrator or the administrator who asks, using the stored role because a token can be older than the role; the API answers 409 with the reason and the pages show it. A lock inside the host keeps the check and the change together, so it does not cover several hosts on one database.
