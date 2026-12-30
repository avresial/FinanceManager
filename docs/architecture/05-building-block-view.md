# 5. Building block view

[Architecture index](README.md)

## 5.1 Level 1: system and repository map

The deployable system consists of the API host and the browser assets it publishes. The host composes Application and Infrastructure; the browser composes Components and shared Application/Domain types. AppHost orchestrates local infrastructure rather than becoming a production business service.

```mermaid
flowchart TB
    subgraph Browser["🖥 Browser (WASM)"]
        WebUi["FinanceManager.WebUi<br/>bootstrap · root components"]
        Comp["FinanceManager.Components<br/>pages · typed HTTP clients · snapshots"]
    end
    subgraph Server["☁️ API host process"]
        Api["FinanceManager.Api<br/>controllers · hubs · workers · MCP · migrations"]
        Infra["FinanceManager.Infrastructure<br/>EF Core · repositories · provider adapters"]
        App["FinanceManager.Application<br/>use cases · valuation · performance · orchestration"]
    end
    subgraph Core["🧩 Shared core (no framework refs)"]
        Dom["FinanceManager.Domain<br/>entities · contracts · value types"]
        Con["FinanceManager.Contracts<br/>wire DTOs · requests · enums"]
    end
    subgraph Ops["🧰 Host support"]
        AppHost["AppHost (Aspire)"]
        SD["ServiceDefaults<br/>OTel · resilience · health"]
    end
    WebUi --> Comp
    Comp -->|HTTP at runtime| Api
    Comp --> App
    Api --> Infra --> App --> Dom
    App --> Con
    Comp --> Con
    Api --> SD
    AppHost -.orchestrates.-> Api
    classDef core fill:#1f6f8b,color:#fff
    class Dom,Con core
```

| Block / path | Owns | Boundary and evidence |
|---|---|---|
| [FinanceManager](../../code/FinanceManager) / `FinanceManager.WebUi.csproj` | WASM root components, browser bootstrap, API-base client, browser storage/authorization registrations | [Program.cs](../../code/FinanceManager/Program.cs); no controller or persistence implementation |
| [FinanceManager.Components](../../code/FinanceManager.Components) | Feature pages/components, typed HTTP clients, browser services, caches/snapshots and interactive state | [ServiceCollectionExtension](../../code/FinanceManager.Components/ServiceCollectionExtension.cs); no API/Infrastructure project reference |
| [FinanceManager.Api](../../code/FinanceManager.Api) | HTTP controllers, middleware, bearer/OAuth setup, SignalR, hosted workers, EF migrations, static client hosting | [Program.cs](../../code/FinanceManager.Api/Program.cs); route/host and worker coordination rather than reusable financial calculations |
| [FinanceManager.Application](../../code/FinanceManager.Application) | Use-case services, valuation/performance, providers and fallback coordination, import/insight/label orchestration, seeders, shared browser services | [registrations](../../code/FinanceManager.Application/ServiceCollectionExtension.cs); no Infrastructure project dependency or direct EF context |
| [FinanceManager.Contracts](../../code/FinanceManager.Contracts) | Financial transaction wire DTOs, request records, label payloads and transport enums | Independent project; no Domain, application, persistence or web framework dependencies |
| [FinanceManager.Domain](../../code/FinanceManager.Domain) | Entities, repository and service contracts, value/result types, commands, and remaining legacy DTOs/read models | [project](../../code/FinanceManager.Domain/FinanceManager.Domain.csproj); no other project reference or ASP.NET/EF package reference |
| [FinanceManager.Infrastructure](../../code/FinanceManager.Infrastructure) | EF context/model/configurations, repositories and cache decorators, external market/FX/AI adapters, OAuth persistence support | [AppDbContext](../../code/FinanceManager.Infrastructure/Persistence/AppDbContext.cs), [registrations](../../code/FinanceManager.Infrastructure/ServiceCollectionExtension.cs); no page or controller definitions |
| [AppHost](../../code/AppHost) | Aspire PostgreSQL 17 resource, persistent local volume, pgAdmin, API startup/reference/wait | [AppHost.cs](../../code/AppHost/AppHost.cs); local orchestration, no feature logic |
| [ServiceDefaults](../../code/ServiceDefaults) | OpenTelemetry, HTTP resilience/discovery defaults, health endpoints | [Extensions.cs](../../code/ServiceDefaults/Extensions.cs); shared host concerns |
| [FinanceManager.Tests.Unit](../../code/FinanceManager.Tests.Unit) | Direct controller/service/domain tests, mocks, bUnit components | [project](../../code/FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj); grouped by layers/features |
| [FinanceManager.Tests.Integration](../../code/FinanceManager.Tests.Integration) | Test hosts, route/auth behavior, repository/provider-specific fixtures | [FinanceManagerApiTestApp](../../code/FinanceManager.Tests.Integration/FinanceManagerApiTestApp.cs); InMemory default is not production-provider equivalence |
| [FinanceManager.Tests.Architecture](../../code/FinanceManager.Tests.Architecture) | Compiled dependency rules and controller test-file coverage convention | [LayerDependencyTests](../../code/FinanceManager.Tests.Architecture/LayerDependencyTests.cs), [ControllerCoverageTests](../../code/FinanceManager.Tests.Architecture/ControllerCoverageTests.cs) |
| [FinanceManager.Benchmarks](../../code/FinanceManager.Benchmarks) | Isolated performance measurements | [project](../../code/FinanceManager.Benchmarks/FinanceManager.Benchmarks.csproj); [benchmark guide](quality/benchmarks.md) |

Additional repository areas:

| Path | Purpose |
|---|---|
| [code/FinanceManager.slnx](../../code/FinanceManager.slnx) | Source solution and project list; `code/` is the implementation source of truth |
| [.github](../../.github) | CI/CD, labels, issue/PR templates, and Copilot instructions |
| [.claude/skills](../../.claude/skills) | Repository agent workflows, including app usage, UI testing, and changelog instructions |
| [resources](../../resources) | Checked-in non-code data, currently including currency-rate CSV input |
| [scripts](../../scripts) | Repository utilities such as bank CSV encoding repair and the changelog fragment compiler |
| [changelog](../../changelog/README.md) | Pending changelog fragments, compiled into `CHANGELOG.md` on request (CI only validates them) |
| [ReadmeElements/Imgs](../../ReadmeElements/Imgs) | README visual assets |
| [docs/architecture](README.md) | Architecture, detailed concepts, operations, quality evidence, and dated audits |
| [README.md](../../README.md), [CHANGELOG.md](../../CHANGELOG.md), [CLAUDE.md](../../CLAUDE.md), [AGENTS.md](../../AGENTS.md) | Product entry point, release history, and governing contributor/agent instructions |

The earlier structure document listed `sample-data/` and root `_framework/`, `_content/`, `index.html`, and compressed published assets. Those paths are absent in this checkout. Publishing generates browser assets for the API; generated output is not an editable source block.

## 5.2 Project-reference view

Arrows below mean **direct `ProjectReference`**, not runtime calls or ideal dependency direction. The diagram is derived from the current `.csproj` files. Transitive references are intentionally not drawn.

```mermaid
flowchart TB
    AppHost --> Api
    AppHost --> WebUi
    Api --> Infrastructure
    Api --> WebUi
    Api --> Defaults[ServiceDefaults]
    WebUi[FinanceManager.WebUi] --> Components
    Components --> Contracts
    Api --> Contracts
    Components --> Application
    Infrastructure --> Application
    Application --> Contracts
    Application --> Domain
    Benchmarks --> Api
    Benchmarks --> Defaults
    Unit[Tests.Unit] --> Api
    Unit --> Components
    Integration[Tests.Integration] --> Api
    Integration --> Components
    Integration --> Defaults
    Architecture[Tests.Architecture] --> Domain
    Architecture --> Application
    Architecture --> Infrastructure
    Architecture --> Api
    Architecture --> Components
    Architecture --> WebUi
```

Reference evidence: [API](../../code/FinanceManager.Api/FinanceManager.Api.csproj), [WebUi](../../code/FinanceManager/FinanceManager.WebUi.csproj), [Components](../../code/FinanceManager.Components/FinanceManager.Components.csproj), [Infrastructure](../../code/FinanceManager.Infrastructure/FinanceManager.Infrastructure.csproj), [Application](../../code/FinanceManager.Application/FinanceManager.Application.csproj), [Domain](../../code/FinanceManager.Domain/FinanceManager.Domain.csproj), [AppHost](../../code/AppHost/AppHost.csproj), [ServiceDefaults](../../code/ServiceDefaults/ServiceDefaults.csproj), and the verification projects in the table above.

Domain, Contracts and ServiceDefaults have no project references. Application references Domain and Contracts directly; Infrastructure references Application directly but its types must not depend on Contracts. Components references Application and Contracts, and API references Contracts directly for its HTTP payloads. API obtains Application/Domain transitively and references WebUi to host its built client. AppHost's WebUi reference exists even though [AppHost.cs](../../code/AppHost/AppHost.cs) currently creates only API and PostgreSQL resources. The architecture tests analyze type dependencies; a packaging reference is not the same as a server type depending on a UI type.

## 5.3 Level 2: feature slices and shared services

Feature organization is similar across projects but not identical: Domain/Application primarily use named feature folders; API/Infrastructure/Components use `Features/`. The owner ledger lives in `Transactions/{Cash,Bonds,Investments,Import,Export,Shared}`, with `Portfolio/`, `Assets/`, `Currencies/`, `Labels/` and `MoneyFlow/` beside it. Shared infrastructure concerns use `Shared/`, `Persistence/`, and bootstrap registrations. Folder names are navigation aids, not independently isolated bounded contexts.

```mermaid
flowchart LR
    subgraph Resp["Feature responsibilities (navigation, not bounded contexts)"]
        direction TB
        T["Transactions — Cash · Bonds · Investments · Import · Export"]
        P["Portfolio — Valuation · Performance · Dividends"]
        AS["Assets — Catalog · Discovery · Pricing"]
        MF["MoneyFlow — Balances · NetWorth · Forecast · SavingsRate"]
        DSH["Dashboard — overview · transaction log · cache"]
        LB["Labels · TransactionRules · Alerts · Insights"]
        CUR["Currencies — FX resolution · rates"]
        ID["Identity · Administration · MCP"]
    end
    subgraph Slice["Example slice: cash transactions across projects"]
        direction TB
        S1["Components/Features/Transactions/Cash"]
        S2["Api/Features/Transactions/Cash"]
        S3["Contracts/Transactions"]
        S4["Application/Transactions/Cash · Transactions/Import"]
        S5["Domain/Transactions/Cash"]
        S6["Infrastructure/Features/Transactions/Cash"]
        S1 -->|HTTP| S2 --> S4 --> S5
        S6 -.implements.-> S5
        S1 & S2 --> S3
    end
    T --> Slice
```

Small calculation rules that several layers need are Domain value types, so Application, Infrastructure and Components share one definition instead of re-deriving it: [CalendarMonth](../../code/FinanceManager.Domain/Shared/CalendarMonth.cs) (month start and inclusive month end, UTC unless the caller passes a kind), [Percentage](../../code/FinanceManager.Domain/Shared/Percentage.cs) (`null` for a zero base) and [GainLoss](../../code/FinanceManager.Domain/MoneyFlow/Entities/GainLoss.cs) (amount and percent against cost basis, 0% without one).

| Feature/refinement | Principal model and implementation responsibilities | Evidence |
|---|---|---|
| Identity | Users, roles, gift codes, lockout, rotating refresh sessions, development login, guest sandbox lifecycle | [Domain Identity](../../code/FinanceManager.Domain/Identity), [Application Identity](../../code/FinanceManager.Application/Identity), [API Identity](../../code/FinanceManager.Api/Features/Identity) |
| Cash entries and imports | Transactions, CSV mapping, conflicts, import persistence, async job status/progress | [cash contracts](../../code/FinanceManager.Domain/Transactions/Cash), [import service](../../code/FinanceManager.Application/Transactions/Import/CashImportService.cs), [import API](../../code/FinanceManager.Api/Features/Transactions/Cash) |
| Assets and investments | Asset identity, exchange listing, provider symbol, normalized quote; transactions determine holdings, valuations price listings | [asset model](../../code/FinanceManager.Domain/Assets/Entities), [InvestmentValuationService](../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentValuationService.cs), [asset repositories](../../code/FinanceManager.Infrastructure/Features/Assets/Repositories) |
| Bonds | Bond details, currency, unit value, owned entries, import, and bond-specific calculations | [Domain Bonds](../../code/FinanceManager.Domain/Transactions/Bonds), [Application Bonds](../../code/FinanceManager.Application/Transactions/Bonds) |
| Portfolio performance and money flow | Native movement ledger, opening/closing valuation, money-weighted return, attribution, financial flow and recurring-payment analysis | [performance services](../../code/FinanceManager.Application/Portfolio/Performance), [MoneyFlow](../../code/FinanceManager.Application/MoneyFlow) |
| Dashboard | Owner-wide query orchestration, financial cards and charts, per-user invalidation, rendered snapshots, and a cursor-paged transaction log | [Application Dashboard](../../code/FinanceManager.Application/Dashboard), [Domain dashboard contracts](../../code/FinanceManager.Domain/Dashboard), [Components Dashboard](../../code/FinanceManager.Components/Features/Dashboard) |
| Labels, rules, insights, alerts | Automatic/generated classification, transaction automation, owner-wide insights generation (`InsightsContextBuilder` sends only bounded, label-free `[cash]` and `[bonds]` rows of the owner), currency-scoped alert evaluation | [labels](../../code/FinanceManager.Application/Labels), [rules](../../code/FinanceManager.Application/TransactionRules), [insights](../../code/FinanceManager.Application/Insights), [alerts](../../code/FinanceManager.Application/Alerts) |
| Administration and maintenance | Users and bonds (one page each: the list, and a side panel for the chosen user or bond), provider/key configuration, logs, retention, health, price backfill, maintenance actions | [API Administration](../../code/FinanceManager.Api/Features/Administration), [API Maintenance](../../code/FinanceManager.Api/Features/Maintenance), [Application Administration](../../code/FinanceManager.Application/Administration) |
| Admin Dashboard | Up to five live problem groups from the latest 50 warnings, errors and critical events, ordered by newest occurrence, with a detail inspector and platform totals, one chart with activity and sign-up views, and AI labelling progress | [Dashboard component](../../code/FinanceManager.Components/Features/Administration/Components/AdminDashboard.razor), [recent problems](../../code/FinanceManager.Components/Features/Administration/Components/AdminLogsCard.razor) |
| MCP | Discovery, OAuth bridge/authorization, user-scoped tool groups, client grant revocation | [API MCP](../../code/FinanceManager.Api/Features/Mcp), [OAuth infrastructure](../../code/FinanceManager.Infrastructure/Features/Mcp/OAuth) |

Financial alerts belong to the owner, not to an account. `AccountBalance` ("Cash balance"), `CategorySpending`, `MerchantSpending` and `LargeTransaction` carry a required `CurrencyId` and compare native amounts in that currency with no FX conversion; `SubscriptionPriceChange` has none, and the service validates that one rule (`ValidateCurrencyAsync`) for create and update. `FinancialAlertService` loads only what the enabled alerts need: `ICashTransactionReader.GetPositions` for the pooled balance per currency, a keyset-paged `GetHistory` over the longest bounded period (at most 31 days) for current-month and 7/30-day alerts, and one SQL command in `FinancialAlertRepository.GetAllTimeEvaluationData` for all-time alerts. A subscription price alert fires once per price change: it remembers the last payment it checked of every subscription, so several payments at a new price in one import still fire it, and a reported change does not fire it again ([rules](slices/money-flow.md#when-a-price-alert-fires)). Re-enabling an alert whose currency is missing (`SetAlertEnabledStatus.CurrencyRequired`) or no longer exists (`CurrencyInvalid`, as the legacy account table had no currency foreign key) is refused with a 400; the Alerts page shows such an alert as "Choose currency" and turns it back on when a currency is saved. A stored period outside the three bounded ones and `AllTime` fails that alert's evaluation instead of widening the history read. The retired `accountId` query key of `FinancialInsights` get-latest and generate is rejected with 400 so an old scoped caller never becomes an owner-wide AI request. The `MigrateAlertsToCurrencyScope` migration prefilled `CurrencyId` only from an exact owned currency account, disabled all four cash types with their trigger state (status, fingerprint, last trigger time and value) reset, and cleared the legacy `AccountId`; `DropFinancialAccounts` later dropped that column. Insights are generated and read for the whole owner; insights generated per account before the contract stay readable without their account link.

A failed alert check propagates to the API error handler. Checks after a committed transaction, import or rule change are best effort and preserve cancellation. The Alerts page opens the matching payments at `Alerts?alert={id}`. Dashboard calls `POST api/FinancialAlerts/limits/{currencyId}` for [active limits](../../code/FinanceManager.Application/Alerts/Services/AlertLimitService.cs). A condition error fails that projection. The server ranks passed limits first, then by relative distance to the threshold. Only display amounts use the latest available rate into the requested currency. A missing rate leaves the progress and status intact. Unmatched large payments and subscription price changes have no measured value.

## 5.4 Level 3: selected internal boundaries

### Core domain model

```mermaid
classDiagram
    direction LR
    class ILedgerEntry {
        <<interface>>
        UserId
        EntryId
        PostingDate
        ValueChange
    }
    class CashEntry {
        int UserId
        int CurrencyId
        decimal ValueChange
        string Description
        string? ContractorDetails
    }
    class BondEntry {
        int UserId
        int BondDetailsId
        decimal ValueChange (units)
    }
    class BondDetails {
        Name · Issuer · Type
        Currency · UnitValue
        CalculationMethods
    }
    class InvestmentTransaction {
        long UserId
        long AssetListingId
        Type (Buy/Sell)
        Quantity · UnitPrice
        string Currency
        decimal? Fee
    }
    class DividendPayment {
        int UserId
        long AssetListingId
        DateOnly PaymentDate
        decimal Amount · string Currency
    }
    class Asset {
        Name · Type
        Isin · ShareClassFigi · CompositeFigi
        BaseCurrency
    }
    class AssetListing {
        Ticker · ExchangeMic?
        TradingCurrency?
        PriceMultiplier
    }
    class MarketDataSymbol {
        Provider · Symbol
        IsPrimary · IsEnabled
        LastError
    }
    class PriceQuote {
        Price · Currency (normalized)
        RawPrice · RawCurrency
        PriceTime · Provider
    }
    class Currency {
        Id · ShortName · Symbol
    }
    class FinancialLabel {
        Name
        Classifications
    }
    ILedgerEntry <|.. CashEntry
    ILedgerEntry <|.. BondEntry
    CashEntry --> Currency : pooled per currency
    BondEntry --> BondDetails : pooled per definition
    InvestmentTransaction --> AssetListing : pooled per listing
    DividendPayment --> AssetListing
    Asset "1" *-- "many" AssetListing
    AssetListing "1" *-- "many" MarketDataSymbol
    AssetListing "1" *-- "many" PriceQuote
    CashEntry "many" -- "many" FinancialLabel
    BondEntry "0..1" -- "many" FinancialLabel : legacy nullable FK
    InvestmentTransaction "many" -- "many" FinancialLabel
```

Every owned row carries its owner key directly; there is no account aggregate between the user and the entries ([ADR 0008](decisions/0008-owner-keyed-transaction-ledger.md)).

### Persistence map

```mermaid
erDiagram
    Users ||..o{ CurrencyEntries : "UserId key"
    Users ||..o{ BondEntries : "UserId key"
    Users ||..o{ InvestmentTransactions : "UserId key"
    Users ||..o{ DividendPayments : "UserId key"
    Users ||..o{ FinancialInsights : "UserId key"
    Users ||--o{ FinancialAlerts : "FK"
    Users ||--o{ TransactionRules : "FK"
    Users ||--o{ RecurringSubscriptions : "FK"
    Currencies ||..o{ CurrencyEntries : "CurrencyId key"
    Bonds ||--o{ BondEntries : "BondDetailsId FK"
    Bonds ||--o{ BondCalculationMethod : "FK"
    Currencies ||--o{ Bonds : "CurrencyId FK"
    Assets ||--o{ AssetListings : ""
    Assets ||--o{ AssetIdentifiers : ""
    AssetListings ||--o{ MarketDataSymbols : ""
    AssetListings ||--o{ PriceQuotes : ""
    MarketDataSymbols |o--o{ PriceQuotes : "optional provenance FK"
    AssetListings ||--o{ InvestmentTransactions : ""
    AssetListings ||--o{ DividendPayments : ""
    FinancialLabels }o--o{ CurrencyEntries : "label join"
    BondEntries |o--o{ FinancialLabels : "BondAccountEntryEntryId"
    FinancialLabels }o--o{ InvestmentTransactions : "label join"
    FinancialLabels ||--o{ FinancialLabelClassifications : ""
    ExchangeRateMisses {
        string FromCurrency PK
        string ToCurrency PK
        date Date PK
        datetime ConfirmedAtUtc
    }
    ExchangeRates {
        string FromCurrency
        string ToCurrency
        date Date
        decimal Rate
    }
    AiProviderConfigurations ||..o{ AiProviderModels : "ProviderName"
    AiProviderConfigurations ||..o{ AiFallbackEntries : "ProviderName"
```

Tables not drawn: `RefreshTokens`, `ActiveUsers`, `NewVisits`, `GiftCodes`, `PasswordResetTokens`, `CsvHeaderMappings`, `LogEntries`, `ExternalServiceConfigurations`, `MaintenanceApiKeys` and the OpenIddict tables. Dotted lines are keys without a database foreign key (solid lines are foreign keys); owned ledger rows are removed by application code rather than database cascades — see the user-deletion rules below. Source: [AppDbContext](../../code/FinanceManager.Infrastructure/Persistence/AppDbContext.cs) and [configurations](../../code/FinanceManager.Infrastructure/Persistence/Configurations).

### Asset identity, quote, and valuation

```mermaid
flowchart LR
    A["Asset<br/><i>what it is</i><br/>ISIN · FIGI"] --> L["AssetListing<br/><i>where it trades</i><br/>ticker · MIC · currency · multiplier"]
    L --> S1["MarketDataSymbol<br/>Alpha Vantage"]
    L --> S2["MarketDataSymbol<br/>Twelve Data"]
    L --> S3["MarketDataSymbol<br/>EODHD"]
    S1 & S2 & S3 -->|"fetch by priority"| Q["PriceQuote<br/>normalized price + raw provenance"]
    T["InvestmentTransaction<br/><i>what the owner did</i>"] -->|"Σ signed quantity"| H["Holding per listing"]
    H --> V["Valuation = qty × price × FX"]
    Q --> V
```

Catalog, quote ingestion and pricing rules: [assets and pricing](slices/assets-pricing.md). Holdings, cost basis and the period ledger: [portfolio valuation and returns](slices/portfolio-valuation.md).

### Persistence and cache decoration

[AppDbContext](../../code/FinanceManager.Infrastructure/Persistence/AppDbContext.cs) owns the shared model and applies configurations. Repository contracts live with domain features; Infrastructure supplies adapters. Currency/bond entry repositories are wrapped by cached decorators registered in [AddCachedEntryRepositories](../../code/FinanceManager.Infrastructure/ServiceCollectionExtension.cs). Owner resolution and invalidation are explicit collaborators; cached reads cannot be treated as an independent source of truth.

Owner-scoped readers, positions, the transaction log and `ILedgerEntry`: [owner ledger](slices/owner-ledger.md#history-readers-and-positions).

### Browser state and snapshots

[ISnapshotService](../../code/FinanceManager.Components/Shared/Services/ISnapshotService.cs) stores a surface's last-rendered model. [SnapshotRefreshCoordinator](../../code/FinanceManager.Components/Shared/Services/SnapshotRefreshCoordinator.cs) paints it, invokes a fresh load, compares content, and persists changed rendered state. The caller owns [RefreshVersionGate](../../code/FinanceManager.Components/Shared/Services/RefreshVersionGate.cs) and context matching. [LocalStorageStateCacheService](../../code/FinanceManager.Components/Shared/Services/LocalStorageStateCacheService.cs) is a different TTL cache that may skip a fetch. See [UI snapshots](concepts/ui-snapshots.md).

### Background jobs

```mermaid
flowchart LR
    subgraph Producers
        P1["CashTransactionsController<br/>POST import"]
        P2["OwnerInvestmentImportController<br/>start + resolve"]
        P3["Login / insights endpoint"]
        P4["Cash create · startup scan"]
        P5["Maintenance / admin backfill<br/>+ weekly GitHub cron"]
        P6["ILogger sink"]
        P7["MissingPriceFetchController"]
    end
    subgraph Channels["In-process channels (not durable)"]
        C1[[Cash import channel<br/>bounded 256]]
        C2[[Investment import queue<br/>1 job per owner]]
        C3[[Insights channel]]
        C4[[Label-setter channel]]
        C5[[Price backfill channel]]
        C6[[Log entry queue]]
        C7[[Missing price fetch<br/>1 run at a time]]
    end
    subgraph Workers["Hosted services"]
        W1[CashImportBackgroundService]
        W2[InvestmentImportJobs]
        W3[InsightsGenerationBackgroundService]
        W4[LabelSetterBackgroundService]
        W5[PriceBackfillBackgroundService]
        W6[LogEntryPersistenceBackgroundService]
        W7[MissingPriceFetchBackgroundService]
    end
    P1 --> C1 --> W1
    P2 --> C2 --> W2
    P3 --> C3 --> W3
    P4 --> C4 --> W4
    P5 --> C5 --> W5
    P6 --> C6 --> W6
    P7 --> C7 --> W7
    W1 & W4 -->|progress| HUB((SignalR hubs))
    O["Other hosted services: GuestSessionCleanup · LogRetention ·<br/>StartupBackfill · LabelSetterStartup · DatabaseInitializer"]
```

The host registers channels and services for insights, labels, currency import, price backfill, missing prices, guest cleanup, and database logs/retention in [ApiConfigurationExtensions](../../code/FinanceManager.Api/ApiConfigurationExtensions.cs). Singleton channels/stores admit and track work; workers create scopes to resolve repositories and services. This allows request handlers to return before execution, but it does not create durable distributed queues. The [runtime view](06-runtime-view.md) details currency import admission, execution, notification, and conflict resolution.

### Core slices

The deep dives on the core financial logic live in [slice articles](slices/README.md). Each article has one picture, main flows, invariants, edge cases, a code map and its tests.

```mermaid
flowchart LR
    OL["Owner ledger<br/>cash · bonds · trades · dividends<br/>positions · history · deletion"]
    AP["Assets and pricing<br/>catalog · symbols · quotes · price lookup"]
    PV["Portfolio valuation and returns<br/>holdings · cost basis · MWR · TWR · dividends"]
    IM["Imports<br/>cash · bond · investment pipelines · conflicts"]
    MF["Money flow and net worth<br/>labels · savings rate · forecast"]
    IM -->|writes| OL
    IM -->|adds instruments| AP
    OL -->|trades, bond entries| PV
    AP -->|prices| PV
    OL -->|cash positions, entries| MF
    PV -->|investment value| MF
```

| Slice | Read it when you change |
| --- | --- |
| [Owner ledger](slices/owner-ledger.md) | Owner APIs, entry repositories, positions, transaction history, user deletion |
| [Assets and pricing](slices/assets-pricing.md) | Asset catalog, symbol resolution, quote ingestion, price/FX conversion |
| [Portfolio valuation and returns](slices/portfolio-valuation.md) | Holdings, cost basis, valuation basis, returns, dividends |
| [Imports](slices/imports.md) | CSV wizards, import jobs, conflict detection and resolution |
| [Money flow and net worth](slices/money-flow.md) | Net worth, liabilities, savings/investment rate, spending, forecast |

### Owner-scoped labels, transaction rules and MCP tools

The AI label setter works on the owner's cash entries by user id only: `ILabelSetterChannel` queues `(UserId, entry ids)`, `LabelSetterBackgroundService` skips guest and zero ids (guest sandboxes never reach the shared labeling queue), and `ITransactionEntryRepository.GetByIds`/`AddLabels` take the owner id and filter on the entry's own `UserId`, so a mixed-owner request labels nothing foreign. `AddLabels` busts the owner's cache tags. The startup scan queues one job per real user (the configured demo user and negative guest ids are excluded in SQL) and the progress tracker reports the user, not an account. Cash `Create` queues an unlabelled, described entry for non-guest owners.

Label actions store label names, not ids. `LabelChangeService` therefore renames a label and rewrites those names in the rules of all users in one repeatable-read transaction, after [locking label changes](08-crosscutting-concepts.md): a rule edited at the same moment makes the rename fail rather than lose the edit. Only actions refer to labels; conditions and rules whose JSON cannot be read are left as stored. `LoadApplicationAsync` reads no labels when no rule is enabled. Otherwise it reads the labels between two reads of the rules, and starts again when the enabled actions changed in between.

Transaction rules no longer know accounts: `TransactionFacts` and the rule DTOs carry contractor, description, amount, direction and labels, the `Account` condition is retired and rejected by validation, and `POST api/TransactionRules/apply` takes `{ confirmed, entryId? }` and rejects any other JSON member (so a legacy `accountId` request can never turn into "apply to everything"). `TestAsync` and retroactive apply page the owner's cash newest first through `ICashTransactionReader.GetHistory` in bounded keyset pages. With no enabled rule, retroactive apply reads no history and reports the count of the owner's cash entries. A page boundary in the cash, bond and trade histories also repeats the cursor date as a plain `PostingDate <=` bound, because PostgreSQL cannot start an index scan from the `OR` of date and id alone. The `RetireTransactionRuleAccountConditions` data migration removes persisted `account` conditions in order (case-insensitive, trimmed) and disables each affected rule; enabling a rule that now has no conditions tells in the UI that it changes every new transaction, with Undo. A residual retired condition that the migration could not recognise makes the runtime build that rule disabled (logged once) instead of throwing or matching more. Rule-write traffic needs no quiescing during the dev rollout for this reason.

MCP exposes `who_am_i`, `list_transactions`, `get_transaction` (by `kind` and `transactionId`), `get_investment_portfolio` and `list_reference_data`; the financial-account tools are gone. `list_transactions` reuses the merged owner log service, so its order is the streams' own (posting time, id, kind) and a page never skips a same-day row; it matches `query` against descriptions and labels in the tool and never passes it to the readers, whose SQL search also covers the cash counterparty.

Cash, bonds, trades and dividends have owner-first indexes and no account link: the `DropFinancialAccounts` contract migration removed the `Accounts` table, the account links and the stored running values. Cash and bond owner keys and the cash currency are required. Shared cash import status and conflict resolution operate on owner jobs, and investment listing lookups remain available. See the [owner-key migration runbook](operations/migrations.md#transaction-owner-keys) and the [contract runbook](operations/migrations.md#financial-accounts-contract-1144).

### Financial transaction wire boundary

The [transaction contracts](../../code/FinanceManager.Contracts/Transactions) define owner cash, bond and trade requests. Transaction log DTOs (in `Contracts/Dashboard`) expose signed changes, currency or instrument metadata and labels. Account identifiers are absent from the wire contract.

This is an incremental extraction. Imports, dividends, fee-drag and other existing feature DTOs/read models retain their current ownership until their service/repository boundaries are addressed separately. `AddCurrencyEntryDto` is a domain ledger command. See [ADR 0007](decisions/0007-shared-api-contracts.md).
