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

Nothing stores a running balance: every position is a sum over a partition, computed when read. Trades and dividends are valued in [portfolio valuation and returns](portfolio-valuation.md).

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
    Q1["GetPositions(owner, instant)"] --> P["Pooled balance per partition<br/>+ latest posting date"]
    Q2["GetValueRange(owner, start, end)"] --> RG["Opening balance before start<br/>+ ordered entries inside"]
    RG --> W["OwnerLedgerWalk<br/>prefix sums per partition,<br/>binary search per instant"]
    W --> S1["Daily balance series"]
    W --> S2["Net worth / assets / liabilities series"]
    W --> S3["Cash-flow forecast · bond valuation walk"]
    P --> NOW["Current balances · net worth · distributions"]
```

Two plain no-tracking queries run sequentially on the request's DbContext; there is no position cache.

### Transaction history

```mermaid
flowchart LR
    subgraph Streams["Selected streams, read one after another"]
        CS["Cash"] --- BS["Bonds"] --- IS["Investments"]
    end
    Streams -->|"pageSize + 1 rows each,<br/>after the cursor"| M["Merge: time desc → entry id → kind<br/>(cash · bond · investment)"]
    M --> PG["Page + cursor<br/>(cursorDate, cursorKind, cursorEntryId)"]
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
| Net cash in one currency below zero | Counted as a liability in that currency; nets against same-currency cash only |
| Bond definition deleted from the catalog | An entry whose definition is unchanged on edit stays valid |
| Import commits after the user is deleted | Leaves orphan rows, because owned rows have no FK |
| Guest owner (negative id) | Valid owner; data lives only in the in-memory sandbox |
| Old `/AccountDetails/{id}` style URL | `LegacyRouteRedirect` sends it to Transactions |

## Code map

| Layer | Where |
| --- | --- |
| Components | `Features/Transactions` (page, forms, dialogs, typed clients `CashTransactionsHttpClient`, `BondTransactionsHttpClient`, `InvestmentTradesHttpClient`) |
| Api | `Features/Transactions/{Cash,Bonds,Investments}/Controllers`, `Features/Portfolio/Dividends`, `Features/Dashboard/Controllers/TransactionLogController.cs` |
| Contracts | `Transactions` (owner requests), `Dashboard` (transaction log DTOs) |
| Application | `Transactions/*`, `Dashboard/TransactionLogService.cs` |
| Domain | `Transactions/{Cash,Bonds,Investments,Shared}` |
| Infrastructure | `Features/Transactions/*/Repositories`, `Features/Transactions/Shared` (cache decorator, timestamps) |

## Tests that prove it

- Owner APIs: `CashTransactionsControllerTests`, `BondTransactionsControllerTests`, `OwnerInvestmentTradesControllerTests`, `OwnerDividendsControllerTests` (Tests.Integration).
- Positions and walk: `OwnerLedgerWalkTests` (Tests.Unit/Domain), `SqliteOwnerLedgerReadTests`, `SqliteOwnerEntryRepositoryTests`, `OwnerEntryPostingTimeTests`.
- History: `TransactionLogServiceTests`, `TransactionLogPagingTests`, `TransactionLogSearchTests`, `TransactionLogHasAnyTests`.
- Deletion: `UserDeletionTests`.

## Detailed rules

### Owner-scoped cash and bond entries

[CashTransactionsController](../../../code/FinanceManager.Api/Features/Transactions/Cash/Controllers/CashTransactionsController.cs) (`api/transactions/cash`) and [BondTransactionsController](../../../code/FinanceManager.Api/Features/Transactions/Bonds/Controllers/BondTransactionsController.cs) (`api/transactions/bonds`) create, edit, delete, import and export the caller's cash and bond entries without an account. The owner comes from the principal (zero is rejected, negative guest ids are valid); a missing id, another user's id and another user's import job are all `404`. A cash entry belongs to one currency, chosen explicitly on create (an omitted currency is rejected, not defaulted to PLN, id 0) and kept on update. A bond entry belongs to one bond definition, which an edit may change; an unchanged definition stays valid even if its catalog record is gone. Entries store signed deltas (`ValueChange`). Cash and bond requests carry optional `LabelIds`: omitted keeps the labels on update (none on create), an empty list clears them. Cash create and update run the owner's transaction rules. Responses are the persisted row read back by its generated id as the existing `CurrencyTransactionLogItemDto` / `BondTransactionLogItemDto`. The request contracts stay free of Domain, so date range, text length and label rules are applied at the controller.

The Transactions page is the write surface for these routes. `TransactionsPageActions`, `AddTransactionDialog`, `TransactionsExportDialog` and `TransactionsImportPage` live in `Components/Features/Transactions`; the typed clients `CashTransactionsHttpClient`, `BondTransactionsHttpClient` and `InvestmentTradesHttpClient` call the owner routes. The entry forms, rows and import wizards only know the owner routes: they take no account, and the import wizards return to Transactions. The investment wizard calls both CSV header mapping endpoints with `?investment=true`; the shared `CsvHeaderMappings` store scopes those field names with the `Investment.` prefix. `InvestmentTransactionFormBody` holds the trade fields and save flow, and `InvestmentTransactionForm` wraps it in a dialog frame. The account screens (list, details, add, manage, import, export) and the Accounts section of the navigation menu are gone; the old `/AccountDetails/{id}`, `/ManageAccount/{id}`, `/Import/{id}`, `/Export/{id}` and `/AddAccount` URLs only reach the `LegacyRouteRedirect` page, which sends them to Transactions.

The repositories add `GetByOwner` (one entry, or a partition's date stream, both over `UserId`), `UpdateByOwner` and `DeleteByOwner`; the owner never comes from the entry passed in. `GetEntriesCountPerUser` counts a user's own rows. Import comparison rules are in [imports](imports.md#detailed-rules).

Investment transactions share the global financial-label catalog through the `InvestmentTransactionFinancialLabel` many-to-many table. Currency and bond mappings remain separate. Investment history loads labels with split queries; spending analytics and transaction rules remain currency-scoped.

### Owner-scoped trades and dividends

[OwnerInvestmentTradesController](../../../code/FinanceManager.Api/Features/Transactions/Investments/Controllers/OwnerInvestmentTradesController.cs) (`api/transactions/investment`) and [OwnerDividendsController](../../../code/FinanceManager.Api/Features/Portfolio/Dividends/Controllers/OwnerDividendsController.cs) (`api/dividends`) serve the caller's trades and dividend payments without an account. They take the owner from the principal (zero is rejected, negative guest ids are valid), never from the route or body, and answer `404` for a missing id and for another user's id alike. Trades and dividends are read and written by owner. Instrument discovery, listing metadata and listing prices use `api/investments/instruments`. Import behaviour is in [imports](imports.md).

### History readers and positions

[Cash](../../../code/FinanceManager.Domain/Transactions/Cash/Repositories/ICashTransactionReader.cs), [bond](../../../code/FinanceManager.Domain/Transactions/Bonds/Repositories/IBondTransactionReader.cs) and [investment](../../../code/FinanceManager.Domain/Transactions/Investments/Repositories/IInvestmentTransactionRepository.cs) history readers scope each query to the authenticated owner. Cash requires a known currency ID, including zero. Optional reference metadata can be absent. Each stream applies the inclusive UTC range, cursor, currencies and text search before its limit. Cash and bonds have owner/date/entry indexes. The cash and bond readers also answer `GetPositions` and `GetValueRange`, the pooled balance per currency or bond definition at an instant or over a range, which feed net worth, assets, liabilities and balances; `IInvestmentValuationService` values the owner's pooled holdings per listing (`GetUserValueByListingAsync`) and per day (`GetUserValueSeriesAsync`) through `IInvestmentTransactionRepository.GetValuationInputsByUser`. The valuation API (`api/InvestmentValuation/...`), the typed client, the MCP `get_investment_portfolio` tool, the admin total, the investment paycheck estimate, the capital and benchmark series, unrealized gain/loss and the per-trade valuations on the Transactions page all read that pool for the authenticated user; `TransactionValuations` requires 1 to 200 transaction ids per request. Unrealized gain/loss pools every trade of a listing into one weighted-average cost and every entry of a bond into one position. The portfolio-return services (MWR, TWR, attribution), ETF fee drag and diversification read the same owner pool: trades through `GetCapitalFlowInputsByUser`, `GetValuationInputsByUser` and `GetHoldingsByUserAsOf`, bonds through one `OwnerLedgerWalk` over `IBondTransactionReader.GetValueRange` priced by `PooledBondValuation` (so a bond's units accrue from the latest pooled entry and entries posted during the end date count), cash and bond holdings through `GetPositions`.

Cash and bond entries implement `ILedgerEntry` for owner, identifier, posting date and signed change. Balances are derived from the owner’s transactions. [ADR 0008](../decisions/0008-owner-keyed-transaction-ledger.md).

### Transaction log

[TransactionLogService](../../../code/FinanceManager.Application/Dashboard/TransactionLogService.cs) reads the selected streams sequentially on one scoped DbContext. It orders events by descending timestamp and entry ID, then by cash, bond and investment for exact ties. The dashboard requests up to 100 compact events from `GET api/TransactionLog/Get/{userId}`. The [Transactions page](../../../code/FinanceManager.Components/Features/Transactions/Components/Pages/TransactionsPage.razor) requests `ItemsPage/{userId}` with a range, page size, optional search, repeated `kinds` and `currencies`, and an optional `(cursorDate, cursorKind, cursorEntryId)` continuation. Each selected stream reads one extra row to detect a next page. Trade dates are UTC midnight. Cash and bond payloads carry deltas and labels. Investment payloads carry trade details. The JSON discriminators are `currency`, `bond` and `investment`. The compact events carry a `Subtitle` (first cash label, bond name or ticker). `GET api/TransactionLog/Exists/{userId}` answers whether the owner has any cash, bond, investment or dividend record, probing each source with a short-circuiting existence query (no history is read); Home and the navigation state use it to choose between Welcome and the dashboard. `GET api/TransactionLog/Currencies/{userId}` returns the distinct currencies of the owner's own cash, bond and investment entries, without minor quote units such as GBX, for the page's currency filter; readers normalize requested currency codes themselves and return nothing for a non-positive `Take`.

Both log endpoints carry `TransactionLogEntryDto.CurrencyOrUnit`: cash uses the currency of the cash entry, bonds retain unit quantities labelled `units`, and trades retain signed quantity × unit price in the recorded transaction currency, independently of later listing metadata. `TransactionLogRow` renders that suffix with the existing signed formatter; missing source metadata stays unset rather than substituting the user's preferred currency. No FX conversion, fee adjustment, or change to amount signs is performed.

### User deletion

`UserRepository.RemoveUser` deletes a user and everything they own: cash and bond entries, trades and dividends by owner key, alerts, insights, rules, subscriptions, refresh and reset tokens and the user row. Labels themselves stay, as do the audit tables (`ActiveUsers`, `GiftCodes`). The per-table queries are defined once. On relational providers they run inside one transaction under the execution strategy: the bond-label shadow foreign key is cleared first, then each set is removed with `ExecuteDelete`. On the in-memory provider the owned rows are loaded, their label collections cleared, and everything is removed with one `SaveChanges`. A model-driven test fails when a table with a user key is neither deleted nor listed as kept. Owned rows have no foreign key to the user, so an import committing after the delete leaves orphans. Guest sandboxes drop their whole in-memory database and never reach this delete. The guest seeders write owned rows directly (no account): one pooled PLN cash stream with a monthly loan repayment but no disbursement, bond entries and trades, and Home opens the dashboard when the owner has any transaction.
