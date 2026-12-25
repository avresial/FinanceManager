# Assets and pricing

[Architecture index](../README.md) · [Slices](README.md) · [5. Building blocks](../05-building-block-view.md) · [6.2 Valuation runtime](../06-runtime-view.md#62-investment-account-valuation-and-price-retrieval)

**Answers:** what is this instrument, where does it trade, and what is one unit worth on a given day in the currency I asked for?

## In one picture

```mermaid
flowchart LR
    subgraph Catalog["Shared catalog (not owned by a user)"]
        direction TB
        A["Asset<br/>ISIN · ShareClassFigi · type"]
        ID["AssetIdentifier<br/>extra ids"]
        L["AssetListing<br/>ticker · MIC? · TradingCurrency? · PriceMultiplier"]
        S["MarketDataSymbol ×n<br/>provider · symbol · enabled · primary · LastError"]
        A --> ID
        A --> L --> S
    end
    subgraph Prices["Durable price store"]
        Q["PriceQuote<br/>Price + Currency (normalized)<br/>RawPrice + RawCurrency · provider · day"]
    end
    subgraph Providers["Market-data providers"]
        AV[Alpha Vantage]
        TD[Twelve Data]
        EO[EODHD]
        OF[OpenFIGI<br/>identity + venue discovery]
    end
    S -->|"daily series"| AV & TD & EO
    AV & TD & EO -->|"normalize + upsert"| Q
    Q --> PP["InvestmentPriceProvider<br/>price(listing, currency, day)"]
    FX["Currency exchange<br/>(§6.9)"] --> PP
    PP --> OUT["Success · NotYetPublished · NotFound"]
    OF -.->|"instrument search, admin venues"| L
```

Users never own catalog rows; they own trades that point at a listing ([owner ledger](owner-ledger.md)). Holdings and valuation live in [portfolio valuation and returns](portfolio-valuation.md).

## How it works

### Point price lookup

```mermaid
flowchart TB
    IN["ResolvePriceAsync(listing, target currency, as-of)"] --> V0{"listing id > 0?"}
    V0 -->|no| NF1[NotFound]
    V0 -->|yes| C{"Memory cache hit?<br/>key: guest scope · currency · day · listing"}
    C -->|yes| OK1["Success (cached)"]
    C -->|no| LD{"Listing exists?"}
    LD -->|no| NF2[NotFound]
    LD -->|yes| MD["Price day = last market day ≤ as-of<br/>(weekend → Friday)"]
    MD --> Q1{"Stored quote on or<br/>before that day?"}
    Q1 -->|no| ING["Quote ingestion<br/>(from price day − 7)"] --> Q2{"Quote now?"}
    Q2 -->|no| NF3[NotFound]
    Q1 -->|yes| CV
    Q2 -->|yes| CV{"Convert quote currency → target"}
    CV -->|"price ≤ 0"| NF4[NotFound]
    CV -->|"same currency or FX success"| OK2["Success → cache 60 min"]
    CV -->|"FX not yet published"| NYP["NotYetPublished + retry time"]
    CV -->|"FX unknown, fallback disabled"| NF5[NotFound]
    CV -->|"FX unknown, USD fallback allowed"| USD{"Quote already in USD?"}
    USD -->|yes| OK3["USD amount (Success, never cached)"]
    USD -->|no| UR{"quote currency → USD rate"}
    UR -->|success| OK3
    UR -->|"not yet published"| NYP2["NotYetPublished (never cached)"]
    UR -->|"unknown / ≤ 0"| NF6[NotFound]
```

`GetPricePerUnitResultAsync` returns the typed result above with the USD fallback enabled. The scalar wrappers turn anything but `Success` into `0`: `GetPricePerUnitAsync` keeps the fallback and `GetPriceInTargetCurrencyAsync` disables it. A stored quote is enough to price a listing; a missing or disabled symbol only prevents fetching a new one. A provider switched off on the Service Keys page is skipped without recording a fetch failure, and the discovery caches are keyed on the OpenFIGI switch, so changes apply without a restart. The shared service configuration is always read from the main database.

```mermaid
flowchart LR
    R["GetPricePerUnitSeriesAsync(listing, currency, range)"] --> QS["Quotes in range<br/>(ingest if a day is missing, rule A11)<br/>+ seed quote before the range"]
    QS --> FXP["Per source currency other than the target:<br/>one range FX request"]
    FXP --> FILL["Carry each rate forward<br/>(not onto today) · backfill leading<br/>days with the earliest rate"]
    FXP -->|"no rate anywhere in range"| ONE["One whole-range conversion at the end date<br/>(may use the USD fallback)"]
    FILL & ONE --> DAY["Each day: latest known quote × that day's rate<br/>day skipped when no quote or rate"]
    DAY -->|"a quote was found by the range end"| END["Range end re-priced through the point path<br/>(GetPricePerUnitAsync; written as 0<br/>when NotFound or NotYetPublished)"]
```

Chart series never resolve FX per day, because a per-day fallback multiplied the provider chain by the range length and pushed chart requests past the client timeout.

### Quote ingestion

```mermaid
flowchart TB
    F["FetchAndStoreAsync(listing, start, end)"] --> MK{"Any market day<br/>in window?"}
    MK -->|no| X1[return]
    MK -->|yes| TR["Trim to first/last market day"]
    TR --> SY["Enabled symbols ordered by<br/>provider priority → primary → id"]
    SY -->|none| X2["return (listing surfaces as incomplete)"]
    SY --> LK["Lock per listing (in-process)"]
    LK --> RC{"Day missing that a source<br/>was not yet asked for? (A11)"}
    RC -->|no| X3[return]
    RC -->|yes| LOOP["Next symbol"]
    LOOP --> CD{"Failed recently? (A4)"}
    CD -->|yes| LOOP
    CD -->|no| CUR{"Symbol currency,<br/>else listing TradingCurrency?"}
    CUR -->|none| LOOP
    CUR --> GET["Provider daily series"]
    GET -->|"error · timeout · limit · empty"| REC["Record LastError"] --> LG
    GET -->|prices| NRM["Normalize: × PriceMultiplier, GBX→GBP,<br/>positive only, end-of-day at day start"]
    NRM -->|"no positive quote left"| LOOP
    NRM --> UP["Store own and fitting prices (A12, A13) ·<br/>record success and asked period"] --> LG{"Any price to show<br/>at the end of the window?"}
    LG -->|no| LOOP
    LG -->|yes| DONE["stop; a later call<br/>asks the next source"]
    GET -->|"caller cancelled"| CAN[propagate]
    LOOP -->|"symbols exhausted"| X4["return without a success<br/>(price lookup then reports NotFound<br/>unless an older quote exists)"]
```

### How the catalog grows

```mermaid
flowchart TB
    subgraph Find["Find an instrument"]
        DS["InvestmentInstrumentDiscoveryService<br/>OpenFIGI identity/venues + Alpha Vantage symbol search, merged<br/>search: cached 15 min, degraded results too<br/>admin venue expansion: cached only when complete"]
    end
    subgraph Write["Write to the catalog"]
        U["User investment import<br/>InstrumentImportService"]
        AD["Admin asset editor<br/>AdminAssetDiscoveryService"]
        IQ["Admin Incomplete tab<br/>IncompleteAssetQueueService"]
    end
    DS --> U & AD
    U & AD --> RES["MarketDataSymbolResolutionService<br/>every resolver, no short-circuit"]
    RES --> R1[Alpha Vantage] & R2[Twelve Data] & R3[EODHD]
    R1 & R2 & R3 --> OUTC["resolved · not found · provider unavailable<br/>(each candidate validated by a recent price)"]
    IQ --> ONE["One admin-supplied symbol<br/>validated by its provider's resolver<br/>(listing needs venue + currency first)"]
    OUTC --> CAT[(Catalog)]
    ONE -->|"positive recent price"| CAT
    AD -.->|"ISIN / share-class FIGI → venues"| DS
```

### Listing health

A listing (or an asset with no listing) sits in the admin Incomplete tab while **any** of these independent checks fails. There is no stored status column; the [repository query](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/AssetRepository.cs) evaluates them on every page load.

```mermaid
flowchart LR
    subgraph Q["In the queue if ANY is true"]
        direction TB
        P1["no listing"]
        P2["no venue (ExchangeMic)"]
        P3["no TradingCurrency"]
        P4["asset type = Other"]
        P5["no ISIN, share-class FIGI or composite FIGI"]
        P6["no enabled symbol"]
        P7["no enabled symbol without LastError"]
        P8["no enabled symbol fetched in the last 7 days"]
    end
    V["Incomplete tab: validate symbol<br/>(positive recent price)"] -->|"enables it, clears LastError,<br/>sets last-success time"| P6 & P7 & P8
    F["Successful quote fetch"] -->|"clears LastError,<br/>sets last-success time"| P7 & P8
    E["Failed fetch"] -->|"sets LastError"| P7
    M["Admin metadata edit"] --> P2 & P3 & P4 & P5
```

The checks are independent: a listing that prices fine but has no venue stays in the queue, and a listing with complete metadata but stale symbols is queued too.

## Rules that must hold

| # | Rule | Enforced in |
| --- | --- | --- |
| A1 | Stored price = raw price × `PriceMultiplier`; the currency moves from a minor unit (GBX) to its major unit only when the multiplier is not 1. Raw price and currency are kept for provenance | [PriceQuoteNormalizer.cs](../../../code/FinanceManager.Application/Assets/Pricing/PriceQuoteNormalizer.cs) |
| A2 | Only positive prices are stored; a non-positive converted price is `NotFound`, never a zero valuation | normalizer, [InvestmentPriceProvider.cs](../../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs) |
| A3 | A listing is fetched by one request at a time per process, and coverage is re-checked inside the lock | [PriceQuoteIngestionService.cs](../../../code/FinanceManager.Application/Assets/Pricing/PriceQuoteIngestionService.cs) |
| A4 | A symbol that failed is skipped for 15 minutes, or for a day when another source has already answered for the missing days. A used-up request limit always means 15 minutes; caller cancellation propagates instead of falling through | ingestion service |
| A5 | Valuation uses the latest stored quote on or before the price day, not necessarily that day's quote | price provider |
| A6 | In the typed result `NotYetPublished` is never a number (the scalar wrappers return `0` for it); a USD-fallback amount is never cached under the requested currency | price provider |
| A7 | Guest price-cache keys include the guest session id, because sandboxes reuse listing ids | price provider |
| A8 | `(Ticker, ExchangeMic, TradingCurrency)` is unique only for complete listings (filtered index) | [AssetListingConfiguration.cs](../../../code/FinanceManager.Infrastructure/Persistence/Configurations/AssetListingConfiguration.cs) |
| A9 | No provider HTTP runs inside a catalog database operation | [ValidatedInstrumentImport.cs](../../../code/FinanceManager.Domain/Assets/Discovery/ValidatedInstrumentImport.cs) |
| A10 | Quota-counted Alpha Vantage and Twelve Data calls have local budgets and no automatic HTTP retries | [integrations](../concepts/integrations.md#instrument-import-symbol-searches) |
| A11 | A trading day without a price is asked for wherever it is in the period; up to 7 days at either end are tolerated. If the listing already has a price to show, one call asks at most one source; the next source is asked by a call at least a minute later. Sources are asked by priority, but one that failed last time, or left out the days that are still missing, comes after the others, so it cannot keep them from being asked. A source that answered is not asked for the same days again for 30 days, or for 1 day if the last missing day was under 3 days old at the time (late publishing). The answered period is stored on the symbol (`PricesAskedFrom`, `PricesAskedAt`; null = never asked) and cleared, together with the last error, when its provider, symbol, currency or listing changes | [PriceQuoteCoverage.cs](../../../code/FinanceManager.Application/Assets/Pricing/PriceQuoteCoverage.cs), [MarketDataSymbolRepository.cs](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/MarketDataSymbolRepository.cs) |
| A12 | A source replaces its own prices for every day it returns, so a corrected symbol or a split leaves no mix. It never replaces manual prices or prices of another source | [PriceQuoteMerge.cs](../../../code/FinanceManager.Application/Assets/Pricing/PriceQuoteMerge.cs) |
| A13 | Days without a price next to prices of another source are filled only if both agree within 2%, in the same currency, on the nearest shared day within 7 days on each side where there is one; at least one is needed. A request therefore starts no later than the last earlier price of another source. A source whose history differs by more than 2% (a split or dividends that only one of them adjusts for) cannot fill older days either, so an old date can stay without a price. Manual prices are left out of this comparison. A refused answer still counts as an answer (A11) | same |
| A14 | An answer is dropped, neither stored nor recorded, when the symbol was changed, switched off or removed while the request ran | ingestion service |

## Edge cases

| Situation | Behaviour |
| --- | --- |
| Exchange holiday, or a day the source does not have | One request per enabled source, spread over later calls, then rule A11 |
| Any fetch | The request runs from the start of the period (or of the remembered period, or from the last earlier price of another source, if earlier) through today, so a working source always returns something and an empty answer still means a failure |
| Period without a trading day before today | Judged by the 7 days before today, because today often has no price yet |
| Listing has no enabled symbol | No new fetch; a stored quote on or before the price day still prices it, otherwise `NotFound`; listing appears in the Incomplete tab |
| Neither symbol nor listing names a currency | That symbol is skipped with a warning |
| Provider returns nothing / errors / times out | Error recorded on the symbol; the next symbol is asked at once if the listing has no price to show, otherwise by a later call, also when that call comes days later |
| As-of date is Saturday or Sunday | Priced from the last market day; weekend-only windows never fetch |
| Today's FX rate not yet published | `NotYetPublished` with a retry time; totals omit the position |
| Historical FX missing | USD fallback amount through `GetPricePerUnitAsync`; the quote→USD lookup can itself be `NotYetPublished` or `NotFound` ([R4](../11-risks-and-technical-debt.md)) |
| GBX listing | Multiplier 0.01 stores GBP prices |

## Code map

| Layer | Where |
| --- | --- |
| Components | `Features/Administration` (asset editor, Incomplete tab), `Features/Assets/HttpClients` |
| Api | `Features/Assets/Controllers`: `api/investments/instruments`, `api/admin/assets`, `api/admin/assets/discovery`, `api/admin/assets/incomplete`; `Features/Maintenance` (backfill) |
| Application | `Assets/Pricing`, `Assets/Discovery`, `Assets/Resolution` |
| Domain | `Assets/Entities`, `Assets/Repositories`, `Assets/Discovery` |
| Infrastructure | `Features/Assets/Providers` (clients, resolvers, budgets), `Features/Assets/Repositories` |

## Tests that prove it

- Pricing: `InvestmentPriceProviderTests`, `PriceGapTests`, `PriceQuoteMergeTests`, `PriceQuoteNormalizerTests`, `FallbackStockPriceSourceTests`, `InvestmentPriceBackfillServiceTests` (Tests.Unit/Application/Services/Assets, …/Stocks).
- Discovery and symbols: `MarketDataSymbolResolutionServiceTests`, `InstrumentImportServiceTests`, `AdminAssetDiscoveryServiceTests`, `IncompleteAssetQueueServiceTests`, `InstrumentCatalogMatcherTests`.
- Providers and budgets: `AlphaVantage*Tests`, `TwelveData*Tests`, `Eodhd*Tests`, `OpenFigiClientTests` (Tests.Unit/Infrastructure/Features/Assets/Providers).
- HTTP: `AdminAssetDiscoveryControllerTests`, `IncompleteAssetsControllerTests`, `InvestmentInstrumentDiscoveryControllerTests`, `PriceBackfillControllerTests` (Tests.Integration).

## Detailed rules

### Catalog model

`Asset` identifies the instrument; `AssetListing` describes a tradable listing with optional `ExchangeMic`/`TradingCurrency` (when curated or discovered completely) and price multiplier; `MarketDataSymbol` maps that listing to a provider-specific symbol. [AssetListingConfiguration](../../../code/FinanceManager.Infrastructure/Persistence/Configurations/AssetListingConfiguration.cs) enforces uniqueness on `(Ticker, ExchangeMic, TradingCurrency)` via a filtered index (`ExchangeMic IS NOT NULL AND TradingCurrency IS NOT NULL`) so PostgreSQL and SQL Server treat incomplete listings identically while application import deduplicates incomplete entries by FIGI, ISIN, or ticker/venue. `PriceQuote` stores normalized price/currency together with raw quote metadata and provenance. [InvestmentPriceProvider](../../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs) normalizes and stores provider prices, resolves FX, and caches suitable results; a listing whose symbol and listing both lack a currency cannot be fetched, so it prices as `NotFound` when no usable stored quote exists. [InvestmentTransactionValuationService](../../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentTransactionValuationService.cs) converts historical purchase values using the recorded `InvestmentTransaction.Currency`; later listing enrichment does not reinterpret stored transaction amounts. Current market prices retain their quote/listing currency. Holdings are derived from [investment transactions](../../../code/FinanceManager.Domain/Transactions/Investments/Entities/InvestmentTransaction.cs), not stored quote rows.

### Provider symbol resolution during instrument import

[InstrumentImportService](../../../code/FinanceManager.Application/Assets/Discovery/InstrumentImportService.cs) delegates market-data mapping to [MarketDataSymbolResolutionService](../../../code/FinanceManager.Application/Assets/Discovery/MarketDataSymbolResolutionService.cs). Its Application [resolver port](../../../code/FinanceManager.Application/Assets/Discovery/IMarketDataSymbolResolver.cs) has Alpha Vantage, Twelve Data and EODHD Infrastructure adapters. Each searches the listing identity, correlates ticker/venue/currency and validates a candidate against that provider's recent prices. The orchestrator returns a separate result for each configured adapter; failures do not short-circuit the remaining providers.

Administrator import persists both resolved and failed diagnostic mappings, while user-initiated transaction import saves confirmed external instruments directly to the shared catalog even when venue (`ExchangeMic`), `TradingCurrency`, `AssetType`, or provider symbols are missing. Transaction import carries a [validated import](../../../code/FinanceManager.Domain/Assets/Discovery/ValidatedInstrumentImport.cs) into the atomic database operation so no provider HTTP runs inside it: resolved provider mappings are persisted and enabled, whereas unresolved or unavailable providers leave no symbol rows so listings without enabled symbols surface for later administrative completion. Transaction import refuses an instrument with no catalog or external match, and an external one missing its name or ticker or whose security type is not a stock or ETF and contains a blocked word (case-insensitive: bond, debt, note, bill, govt, muni, option, future, swap, warrant, index, curncy, currency). The type check is a blocklist: a blank or unrecognized type such as `Mutual Fund` is admitted. Existing catalog listings skip this external-instrument check. Existing administrator-maintained asset and mapping values are preserved.

### Admin catalog discovery

The [admin asset editor](../../../code/FinanceManager.Components/Features/Administration/Components/AdminAssets.razor) integrates external search, field review, listing discovery and provider-symbol candidates. [AdminAssetDiscoveryService](../../../code/FinanceManager.Application/Assets/Discovery/AdminAssetDiscoveryService.cs) composes the existing discovery and symbol-resolution services behind [Admin-only endpoints](../../../code/FinanceManager.Api/Features/Assets/Controllers/AdminAssetDiscoveryController.cs). ISIN or share-class FIGI lookup expands a selected instrument to its known venues. Only selected listing drafts trigger symbol resolution. Search, manual entry and listing review stay inside the Assets inspector.

External data stays in a browser draft until confirmation. Existing asset fields require individual acceptance followed by Save; adding a missing listing or symbol never upserts existing catalog metadata or re-enables an existing disabled mapping. New assets and their selected listing/symbol graph are validated before one repository insert/SaveChanges; no provider HTTP runs during persistence. A listing's trading currency does not establish the asset's base currency, and metadata unavailable through the current discovery contracts remains empty. [Service tests](../../../code/FinanceManager.Tests.Unit/Application/Services/Discovery/AdminAssetDiscoveryServiceTests.cs), [UI state tests](../../../code/FinanceManager.Tests.Unit/Components/Features/Administration/AssetInspectorTests.cs) and [API integration tests](../../../code/FinanceManager.Tests.Integration/Features/Assets/Controllers/AdminAssetDiscoveryControllerTests.cs) cover these boundaries.

### Incomplete instrument administration

The Assets administration page includes a Needs attention tab. [IncompleteAssetQueueService](../../../code/FinanceManager.Application/Assets/Discovery/IncompleteAssetQueueService.cs) coordinates a bounded, server-paged [repository query](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/AssetRepository.cs) and recent-price validation before saving a symbol. The [admin-only controller](../../../code/FinanceManager.Api/Features/Assets/Controllers/IncompleteAssetsController.cs) exposes the queue and symbol repair operations to the typed browser client. Missing identity/type/venue/currency, missing enabled symbols, all enabled symbols failing, and no successful fetch within seven days keep a row in the queue; assets without listings are included. Holder counts use positive net investment transaction quantities per user. The selected queue row opens its listing or the asset details. Metadata, each listing and each price source have independent saves. Checked source replacement preserves the previous mapping and its quote history, transfers the primary flag when needed and disables the old mapping in the same write. Known references from trades, dividends or saved prices produce a conflict response when they block deletion. Asset, listing and price-source edits that would break catalog uniqueness, add a second primary listing or exceed a stored length are refused with a 400 before the write. Listing deletes and source replacements run in a serializable transaction. A delete or replacement that collides with another change is refused with a 409 (`concurrent-change`). [Database tests](../../../code/FinanceManager.Tests.Integration/Repositories/AssetCatalogDatabaseTests.cs) check this, the foreign keys and the delete order on PostgreSQL and SQL Server. Successful symbol validation records the price-fetch timestamp and clears its prior error. Optional automatic price backfill is not triggered by this workflow.
