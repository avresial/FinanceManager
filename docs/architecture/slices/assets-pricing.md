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
    V0 -->|yes| C{"Memory cache hit?<br/>key: guest scope · currency · day · listing · its price version"}
    C -->|yes| OK1["Success (cached)"]
    C -->|no| LD{"Listing exists?"}
    LD -->|no| NF2[NotFound]
    LD -->|yes| MD["Price day = last market day ≤ as-of<br/>(weekend → Friday)"]
    MD --> Q1{"Stored quote on or<br/>before that day?"}
    Q1 -->|no| ING["Quote ingestion<br/>(price day − 7 … price day)"] --> Q2{"Quote now?"}
    Q2 -->|no| NF3[NotFound]
    Q1 -->|"yes: latest day, manual first (A13)"| CV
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
    R["GetPricePerUnitSeriesAsync(listing, currency, range)"] --> QS["Quotes in range<br/>(ingest once if a price is missing)<br/>+ seed quote before the range"]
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
    LK --> RC{"Stored quotes cover both edges?<br/>(7-day boundary rule)"}
    RC -->|yes| GAP{"Day missing between stored prices that<br/>a source next to it was not asked for? (A11)"}
    GAP -->|no| X3[return]
    GAP -->|yes| ASK["One request to that source, through today"] --> KEEP["Store own prices and days next to them,<br/>beside manual prices (A12) ·<br/>remember the asked period"]
    RC -->|no| LOOP["Next symbol"]
    LOOP --> CD{"Failed < 15 min ago?"}
    CD -->|yes| LOOP
    CD -->|no| CUR{"Symbol currency,<br/>else listing TradingCurrency?"}
    CUR -->|none| LOOP
    CUR --> GET["Provider daily series"]
    GET -->|"error · timeout · empty"| REC["Record LastError"] --> LOOP
    GET -->|prices| NRM["Normalize: × PriceMultiplier, GBX→GBP,<br/>positive only, end-of-day at day start"]
    NRM -->|"no positive quote left"| LOOP
    NRM --> UP["Upsert quotes · record success"] --> DONE[stop]
    GET -->|"caller cancelled"| CAN[propagate]
    LOOP -->|"symbols exhausted"| X4["return without a success<br/>(price lookup then reports NotFound<br/>unless an older quote exists)"]
```

### How the catalog grows

```mermaid
flowchart TB
    subgraph Find["Find an instrument"]
        DS["InvestmentInstrumentDiscoveryService<br/>OpenFIGI identity/venues + Alpha Vantage symbol search, merged<br/>complete results cached for 15 minutes"]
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

Portfolio valuation reads stored closing quotes and bounded batches of quote history across listings. It uses the same daily quote precedence and checks provider coverage in listing order. A listing that needs a fetch goes through the usual single-listing pricing path.

## Rules that must hold

| # | Rule | Enforced in |
| --- | --- | --- |
| A1 | Stored price = raw price × `PriceMultiplier`; the currency moves from a minor unit (GBX) to its major unit only when the multiplier is not 1. Raw price and currency are kept for provenance | [PriceQuoteNormalizer.cs](../../../code/FinanceManager.Application/Assets/Pricing/PriceQuoteNormalizer.cs) |
| A2 | Only positive prices are stored; a non-positive converted price is `NotFound`, never a zero valuation | normalizer, [InvestmentPriceProvider.cs](../../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs) |
| A3 | A listing is fetched by one request at a time per process, and coverage is re-checked inside the lock | [PriceQuoteIngestionService.cs](../../../code/FinanceManager.Application/Assets/Pricing/PriceQuoteIngestionService.cs) |
| A4 | A symbol that failed is skipped for 15 minutes; caller cancellation propagates instead of falling through | ingestion service |
| A5 | Valuation uses the latest stored quote on or before the price day, not necessarily that day's quote | price provider |
| A6 | In the typed result `NotYetPublished` is never a number (the scalar wrappers return `0` for it); a USD-fallback amount is never cached under the requested currency | price provider |
| A7 | Guest price-cache keys include the guest session id, because sandboxes reuse listing ids | price provider |
| A8 | `(Ticker, ExchangeMic, TradingCurrency)` is unique only for complete listings (filtered index) | [AssetListingConfiguration.cs](../../../code/FinanceManager.Infrastructure/Persistence/Configurations/AssetListingConfiguration.cs) |
| A9 | No provider HTTP runs inside a catalog database operation | [ValidatedInstrumentImport.cs](../../../code/FinanceManager.Domain/Assets/Discovery/ValidatedInstrumentImport.cs) |
| A10 | Quota-counted Alpha Vantage and Twelve Data calls have local budgets and no automatic HTTP retries | [integrations](../concepts/integrations.md#instrument-import-symbol-searches) |
| A11 | When both ends of a period are covered, trading days missing between two stored prices are asked for, with at most one request per call, and only from the source that supplied the nearest automatic price before or after them. If that source is gone or disabled, the gap stays. A source that answered is not asked for the same days again for 30 days, or for 1 day if the day was under 3 days old at the time (late publishing). The answered period is stored on the symbol (`PricesAskedFrom`, `PricesAskedAt`; null = never asked) and cleared when its provider, symbol or listing changes; failures are not remembered (A4) | [PriceGaps.cs](../../../code/FinanceManager.Application/Assets/Pricing/PriceGaps.cs), [MarketDataSymbolRepository.cs](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/MarketDataSymbolRepository.cs) |
| A12 | A gap request replaces the source's own prices and fills days next to them. It never touches prices of another source, whose closes can be on another scale. The market price of a day with a manual price is saved beside it (A13) | same |
| A13 | On the same listing and day, a manual price counts first, followed by a price from an enabled source. If several enabled sources have a price, the one saved first counts, so the answer of a fallback source does not change a day already shown. Older sources remain available on days without a current source price. Removing the manual price reveals the highest-priority market price. Single and range reads apply the same daily rule | [PriceOfTheDay.cs](../../../code/FinanceManager.Domain/Assets/Services/PriceOfTheDay.cs), [PriceQuoteRepository.cs](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/PriceQuoteRepository.cs) |
| A14 | A manual price is given in the listing's trading currency and saved in the major currency (250 GBX as 2.50 GBP), like market prices; `PriceMultiplier` belongs to the source's prices and is not applied. Saving or removing one renews the listing's cached prices for every day, currency and user, and all cached dashboards | [ManualPriceService.cs](../../../code/FinanceManager.Application/Assets/Pricing/ManualPriceService.cs), [ListingPriceVersion.cs](../../../code/FinanceManager.Application/Assets/Pricing/ListingPriceVersion.cs) |
| A15 | Linked quotes are unique by listing, provider, time, type and source. Manual and other unlinked quotes keep the original listing, provider, time and type key. A fetched quote is saved in one transaction with a write lock on its source row, and is skipped if that row is by then switched off, replaced or has another symbol, provider or listing. A row switched off and on again during the fetch is current, so its prices are saved. Editing the symbol of a row in place (`PUT api/admin/assets/symbols/{id}`) keeps the id, so later prices overwrite those saved under the earlier symbol; replacing a source adds a new row and keeps them. Updating or replacing a source and storing new quotes renew the listing's price cache version | [PriceQuoteConfiguration.cs](../../../code/FinanceManager.Infrastructure/Persistence/Configurations/PriceQuoteConfiguration.cs), [PriceQuoteRepository.cs](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/PriceQuoteRepository.cs), [ListingPriceVersion.cs](../../../code/FinanceManager.Application/Assets/Pricing/ListingPriceVersion.cs) |
| A16 | An administrator can ask one chosen source again for the missing days of a month. Only days that still have no price are saved, so no manual price or price of another source is replaced. The administrator chooses the source, so it does not have to be the one next to the gap (A11, A12). One run at a time; it takes turns with the regular price update | [MissingPriceFetchJob.cs](../../../code/FinanceManager.Application/Assets/Pricing/MissingPriceFetchJob.cs), ingestion service |

## Edge cases

| Situation | Behaviour |
| --- | --- |
| Exchange holiday, or a day the source does not have (Alpha Vantage returns only about its latest 100 trading days) | One request, then rule A11; the gap stays |
| Listing has no enabled symbol | No new fetch; a stored quote on or before the price day still prices it, otherwise `NotFound`; listing appears in the Incomplete tab |
| Neither symbol nor listing names a currency | That symbol is skipped with a warning |
| Provider returns nothing / errors / times out | Error recorded on the symbol; next symbol by priority |
| As-of date is Saturday or Sunday | Priced from the last market day; weekend-only windows never fetch |
| Today's FX rate not yet published | `NotYetPublished` with a retry time; totals omit the position |
| Historical FX missing | USD fallback amount through `GetPricePerUnitAsync`; the quote→USD lookup can itself be `NotYetPublished` or `NotFound` ([R4](../11-risks-and-technical-debt.md)) |
| GBX listing | Multiplier 0.01 stores GBP prices; manual prices are stored in GBP too. A manual price saved as GBX before #1415 has no exchange rate and must be saved again |
| Manual price removed on a day without a saved market price | The day is empty again and can be fetched under the usual rules (A11); until then the last known price is carried |
| Manual price on a weekend | Refused, because a weekend is valued at Friday's close. One saved before this rule can still be removed |
| Some rows of a bulk request are refused | The other rows are saved; each refused row is returned with its position and reason |

## Code map

| Layer | Where |
| --- | --- |
| Components | `Features/Administration` (asset editor, Incomplete tab), `Features/Assets/HttpClients` |
| Api | `Features/Assets/Controllers`: `api/investments/instruments`, `api/admin/assets`, `api/admin/assets/discovery`, `api/admin/assets/incomplete`, manual prices, missing prices and their fetch under `api/admin/assets`; `Features/Maintenance` (backfill) |
| Application | `Assets/Pricing`, `Assets/Discovery`, `Assets/Resolution` |
| Domain | `Assets/Entities`, `Assets/Repositories`, `Assets/Discovery` |
| Infrastructure | `Features/Assets/Providers` (clients, resolvers, budgets), `Features/Assets/Repositories` |

## Tests that prove it

- Manual prices: `ManualPriceServiceTests` (unit), `ManualPriceControllerTests` and `AssetCatalogDatabaseTests` (Tests.Integration; the last on PostgreSQL and SQL Server).
- Pricing: `InvestmentPriceProviderTests`, `PriceGapTests`, `PriceQuoteNormalizerTests`, `FallbackStockPriceSourceTests`, `InvestmentPriceBackfillServiceTests` (Tests.Unit/Application/Services/Assets, …/Stocks). Stored asked period: `AddMarketDataSymbolAskedPeriodMigrationTests` (Tests.Integration).
- Missing prices: `MissingPriceDatabaseTests`, `MissingPriceControllerTests`, `MissingPriceFetchControllerTests` (Tests.Integration), `MissingPriceFetchJobTests` and `PriceSourceAnswerTests` (Tests.Unit).
- Discovery and symbols: `MarketDataSymbolResolutionServiceTests`, `InstrumentImportServiceTests`, `AdminAssetDiscoveryServiceTests`, `IncompleteAssetQueueServiceTests`, `InstrumentCatalogMatcherTests`.
- Providers and budgets: `AlphaVantage*Tests`, `TwelveData*Tests`, `Eodhd*Tests`, `OpenFigiClientTests` (Tests.Unit/Infrastructure/Features/Assets/Providers).
- HTTP: `AdminAssetDiscoveryControllerTests`, `IncompleteAssetsControllerTests`, `InvestmentInstrumentDiscoveryControllerTests`, `PriceBackfillControllerTests` (Tests.Integration).

## Detailed rules

### Catalog model

`Asset` identifies the instrument; `AssetListing` describes a tradable listing with optional `ExchangeMic`/`TradingCurrency` (when curated or discovered completely) and price multiplier; `MarketDataSymbol` maps that listing to a provider-specific symbol. [AssetListingConfiguration](../../../code/FinanceManager.Infrastructure/Persistence/Configurations/AssetListingConfiguration.cs) enforces uniqueness on `(Ticker, ExchangeMic, TradingCurrency)` via a filtered index (`ExchangeMic IS NOT NULL AND TradingCurrency IS NOT NULL`) so PostgreSQL and SQL Server treat incomplete listings identically while application import deduplicates incomplete entries by FIGI, ISIN, or ticker/venue. `PriceQuote` stores normalized price/currency together with raw quote metadata and provenance. [InvestmentPriceProvider](../../../code/FinanceManager.Application/Assets/Pricing/InvestmentPriceProvider.cs) normalizes and stores provider prices, resolves FX, and caches suitable results; a listing whose symbol and listing both lack a currency cannot be fetched, so it prices as `NotFound` when no usable stored quote exists. [InvestmentTransactionValuationService](../../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentTransactionValuationService.cs) converts historical purchase values using the recorded `InvestmentTransaction.Currency`; later listing enrichment does not reinterpret stored transaction amounts. Current market prices retain their quote/listing currency. Holdings are derived from [investment transactions](../../../code/FinanceManager.Domain/Transactions/Investments/Entities/InvestmentTransaction.cs), not stored quote rows.

### Provider symbol resolution during instrument import

[InstrumentImportService](../../../code/FinanceManager.Application/Assets/Discovery/InstrumentImportService.cs) delegates market-data mapping to [MarketDataSymbolResolutionService](../../../code/FinanceManager.Application/Assets/Discovery/MarketDataSymbolResolutionService.cs). Its Application [resolver port](../../../code/FinanceManager.Application/Assets/Discovery/IMarketDataSymbolResolver.cs) has Alpha Vantage, Twelve Data and EODHD Infrastructure adapters. Each searches the listing identity, correlates ticker/venue/currency and validates a candidate against that provider's recent prices. The orchestrator returns a separate result for each configured adapter; failures do not short-circuit the remaining providers.

Administrator import persists both resolved and failed diagnostic mappings, while user-initiated transaction import saves confirmed external instruments directly to the shared catalog even when venue (`ExchangeMic`), `TradingCurrency`, `AssetType`, or provider symbols are missing. Transaction import carries a [validated import](../../../code/FinanceManager.Domain/Assets/Discovery/ValidatedInstrumentImport.cs) into the atomic database operation so no provider HTTP runs inside it: resolved provider mappings are persisted and enabled, whereas unresolved or unavailable providers leave no symbol rows so listings without enabled symbols surface for later administrative completion. Transaction import refuses an instrument with no catalog or external match, and an external one missing its name or ticker or whose security type is not a stock or ETF and contains a blocked word (case-insensitive: bond, debt, note, bill, govt, muni, option, future, swap, warrant, index, curncy, currency). The type check is a blocklist: a blank or unrecognized type such as `Mutual Fund` is admitted. Existing catalog listings skip this external-instrument check. Existing administrator-maintained asset and mapping values are preserved.

### Manual prices

[ManualPriceController](../../../code/FinanceManager.Api/Features/Assets/Controllers/ManualPriceController.cs) is for administrators only:

| Request | Answer |
| --- | --- |
| `POST listings/{listingId}/prices/manual` | 200, or 404/400 with the reason as text |
| `POST prices/manual` with `{ prices: [{ listingId, day, price, currency }] }`, at most 10,000 rows | 200 with `{ saved, refused: [{ row, listingId, day, reason, message }] }` |
| `DELETE listings/{listingId}/prices/manual/{yyyy-MM-dd}` | 204, or 404 when the day has no manual price |

Rows without a problem are saved in one step even when others are refused, so one typing mistake does not lose the rest. `row` starts at 0. `reason` is `InvalidPrice`, `InvalidDay` (in the future, on a weekend, or before 1900), `UnknownListing`, `ListingWithoutCurrency`, `WrongCurrency` or `Duplicate`. Every row that shares its listing and day with another valid row is a `Duplicate` and none of them is saved, because nothing tells which price is right. `currency` can be left out; when given it must be the listing's trading currency. A request that cannot be read, such as one with an impossible date, is refused as a whole with 400. When another request saves the same day at the same moment, nothing is saved and the answer is 409. Listings and existing manual prices are each read once per request.

### Instrument picker discovery

Concurrent searches for the same normalized query and OpenFIGI enablement share the provider lookup within one host. The lookup has its own service scope and continues while a caller is still waiting. Complete provider answers use the existing 15-minute cache. A partial response after a provider failure is returned to the current callers and a subsequent search can retry it. Each picker request reads the current catalog in its own scope, ranks its options and issues fresh external selection IDs. See [discovery](../../../code/FinanceManager.Application/Assets/Discovery/InvestmentInstrumentDiscoveryService.cs) and [picker search](../../../code/FinanceManager.Application/Assets/Discovery/InvestmentInstrumentSearchService.cs).

### Admin catalog discovery

The [admin asset editor](../../../code/FinanceManager.Components/Features/Administration/Components/AdminAssets.razor) integrates external search, field review, listing discovery and provider-symbol candidates. [AdminAssetDiscoveryService](../../../code/FinanceManager.Application/Assets/Discovery/AdminAssetDiscoveryService.cs) composes the existing discovery and symbol-resolution services behind [Admin-only endpoints](../../../code/FinanceManager.Api/Features/Assets/Controllers/AdminAssetDiscoveryController.cs). ISIN or share-class FIGI lookup expands a selected instrument to its known venues. Only selected listing drafts trigger symbol resolution. Search, manual entry and listing review stay inside the Assets inspector.

External data stays in a browser draft until confirmation. Existing asset fields require individual acceptance followed by Save; adding a missing listing or symbol never upserts existing catalog metadata or re-enables an existing disabled mapping. New assets and their selected listing/symbol graph are validated before one repository insert/SaveChanges; no provider HTTP runs during persistence. A listing's trading currency does not establish the asset's base currency, and metadata unavailable through the current discovery contracts remains empty. [Service tests](../../../code/FinanceManager.Tests.Unit/Application/Services/Discovery/AdminAssetDiscoveryServiceTests.cs), [UI state tests](../../../code/FinanceManager.Tests.Unit/Components/Features/Administration/AssetInspectorTests.cs) and [API integration tests](../../../code/FinanceManager.Tests.Integration/Features/Assets/Controllers/AdminAssetDiscoveryControllerTests.cs) cover these boundaries.

### Incomplete instrument administration

The Assets administration page includes a Needs attention tab. [IncompleteAssetQueueService](../../../code/FinanceManager.Application/Assets/Discovery/IncompleteAssetQueueService.cs) coordinates a bounded, server-paged [repository query](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/AssetRepository.cs) and recent-price validation before saving a symbol. The [admin-only controller](../../../code/FinanceManager.Api/Features/Assets/Controllers/IncompleteAssetsController.cs) exposes the queue and symbol repair operations to the typed browser client. Missing identity/type/venue/currency, missing enabled symbols, all enabled symbols failing, and no successful fetch within seven days keep a row in the queue; assets without listings are included. Holder counts use positive net investment transaction quantities per user. The selected queue row opens its listing or the asset details. Metadata, each listing and each price source have independent saves. Checked source replacement preserves the previous mapping and its quote history, transfers the primary flag when needed and disables the old mapping in the same write. Known references from trades, dividends or saved prices produce a conflict response when they block deletion. Asset, listing and price-source edits that would break catalog uniqueness, add a second primary listing or exceed a stored length are refused with a 400 before the write. Listing deletes and source replacements run in a serializable transaction. A delete or replacement that collides with another change is refused with a 409 (`concurrent-change`). [Database tests](../../../code/FinanceManager.Tests.Integration/Repositories/AssetCatalogDatabaseTests.cs) check this, the foreign keys and the delete order on PostgreSQL and SQL Server. Successful symbol validation records the price-fetch timestamp and clears its prior error. Optional automatic price backfill is not triggered by this workflow.

### Monthly missing prices

`GET /api/admin/assets/prices/missing/{yyyy-MM}` returns the full month's open gaps for administrators, grouped by provider, exchange, or unknown cause. Listing metadata and enabled providers appear once per listing. Each gap includes the last earlier winning price and its stored currency when available. The response includes the month's saved decisions so an administrator can undo them after reloading. It contains no owner identifiers, holding counts, or quantities.

A trading day in this report is a Monday through Friday strictly before the current UTC date. The current day is still open for publication. The report uses weekday data in the shared market calendar and does not have a holiday feed. A listing is held on a date if at least one owner has positive units after all buys and sells posted through that date. A purchase can introduce a gap on its posting day, and a full sale can remove it on that day. Owners' balances are evaluated independently.

A day is missing when it meets those conditions, has no usable same-day price under A13, and has neither an exchange closure nor a listing acceptance for that day. A price in any stored currency counts, including a quote saved by a former source if it is the daily winner. The previous price shown on a gap follows A13 for each earlier day. Price presence does not depend on exchange-rate availability.

Cause evidence is applied in this order.

1. **Exchange without prices** applies to an exchange/day when at least two listings of that exchange have a gap with qualifying evidence (defined in 2), no listing in the catalog on that exchange has a positive automatic quote for that day, and one of these holds:
   - the evidence comes from at least two providers, or
   - it comes from one provider, and that provider did give a positive automatic quote that day for a listing on another exchange. The provider was therefore working.

   An exchange/day is eligible for a closure decision only when at least one of the providers with evidence for its gaps also has a positive automatic quote on that exchange within seven calendar days on both sides of the gap. This guard prevents an old gap outside a provider's retained history from being offered as a holiday. If the only provider gave nothing anywhere that day, the gaps stay under **Source gave no price**: an outage of the provider and a holiday common to all its exchanges look the same in the stored data. A provider that fails for one exchange only looks like a holiday of that exchange. This cause therefore describes observed prices, and a venue closure still requires an explicit administrator decision.
2. **Source gave no price** applies when exactly one enabled provider has qualifying evidence. Its source mapping must have a remembered answered range containing the gap (A11), the answer must be dated at least three UTC calendar days after the gap (the A11 publishing window), and that mapping must have provided a nearest automatic quote on either side. The report checks all automatic quotes on those adjacent days even across the month boundary. This records a missing usable price in an answered range. It cannot establish why a provider omitted a price or distinguish a holiday, history limits, or unusable data.
3. **Unknown** includes unqueried dates, failed or empty fetches without dated coverage, conflicting source evidence without exchange-wide evidence, and dates for which the retained data cannot establish a cause. A symbol's latest error is insufficient to attribute any particular day.

`PUT /api/admin/assets/prices/missing/{yyyy-MM}/decisions` sets or undoes up to 10,000 exchange/day and listing/day pairs atomically. An acceptance requires a usable earlier quote and follows the listing/day, so it remains in effect if that earlier quote is later edited or removed. Either decision removes a gap from this report. Decisions write separate records and do not change stored quotes, existing valuation or carry-forward rules, shared market calendars, or automatic price fetching. Undo removes the decision, after which the current report rules apply again.

The `/Admin/Prices` page lists the causes for the selected month and shows the action card for the selected group. Source gaps can be fetched again through the background-run API, with the daily limits reported by the server. Choosing another mapped, enabled source requires acknowledging that its prices may use a different scale. Only prices still missing are saved; manual and existing market prices remain intact. Administrators can fill unknown gaps in one batch or add, replace, and remove a manual price by listing and date. Manual prices take precedence over market prices and can be removed to let a saved market price count again. The provider metadata endpoint returns only enabled/key availability and daily limits, never the keys themselves. Alpha Vantage's app-enforced daily request cap is 25 requests per day; Twelve Data uses `TwelveData:DailyCreditLimit`. EODHD has no app-enforced daily cap, so its account plan applies.

The [monthly report service](../../../code/FinanceManager.Application/Assets/Pricing/MissingPriceService.cs) owns the missing-day rule and the exchange closure evidence guard. Its [repository](../../../code/FinanceManager.Infrastructure/Features/Assets/Repositories/MissingPriceRepository.cs) folds historical trades into opening positions and uses set-based month reads plus indexed prior-price probes. [Provider integration tests](../../../code/FinanceManager.Tests.Integration/Repositories/MissingPriceDatabaseTests.cs) cover historical holdings, cause evidence, the seven-day closure guard, price precedence and decisions. [API integration tests](../../../code/FinanceManager.Tests.Integration/Features/Assets/Controllers/MissingPriceControllerTests.cs) cover access and request bounds.

Local measurement on PostgreSQL 17 in Docker on 2026-12-26, with the branch based on `63756c483`: 1,000 held listings on 5 exchanges each missing four weekdays, 2,000 other listings on 15 other exchanges, one provider, roughly 1.69 million quotes across 26 months, and 260,000 invented trades. The service returned all 4,000 gaps in eight database commands. Five warm runs took 299–338 ms including materialization and grouping, with a median of 321 ms. The first call took 784 ms. These timings exclude HTTP serialization. `EXPLAIN (ANALYZE, BUFFERS)` showed indexed price reads and no sequential scan of `PriceQuotes`. The SQL Server plan was not measured. The exchange-coverage query reads the month for every exchange through the price-date index and took 32 ms in the sampled plan. The initial benchmark without that index showed a parallel sequential scan.

### Fetching missing prices again

[MissingPriceFetchController](../../../code/FinanceManager.Api/Features/Assets/Controllers/MissingPriceFetchController.cs) is for administrators only. There is one run for the whole app, so every browser sees the same one, also after a reload. The page polls the status.

| Request to `api/admin/assets/prices/missing-fetch` | Answer |
| --- | --- |
| `POST` with `{ month, provider, listingIds, days? }`: the first day of a month, one source, 1 to 5,000 listings and optionally only some days of that month | 202 with the status; 400 with the reason as text; 409 when a run is active |
| `GET` | 200 with the active or last run; 204 when none was started since the server started |
| `DELETE {id}` | 200 with the last status after the run has ended; 404 for another id. A finished run is left as it is |

```mermaid
flowchart TB
    S["Start: missing days from MissingPriceService<br/>for the chosen listings"] --> N["Next listing"]
    N --> T["Wait for the turn<br/>(regular price update)"] --> R{"Days without a price now?"}
    R -->|none| F["Filled"] --> N
    R -->|some| Q["One request to the chosen source,<br/>first missing day through today"]
    Q -->|answer| V["Save only the missing days<br/>· remember the asked period"] --> C["Filled or still missing"] --> N
    Q -->|"no symbol · refused · error"| P["Failed, with a reason"] --> N
    Q -->|"limit frees up within a minute"| W["Wait, then ask again<br/>(at most 3 times)"] --> T
    Q -->|"daily limit · switched off<br/>· 5 errors or 20 refusals in a row"| E["Ended early; the rest stays missing"]
```

The status counts days: `totalDays`, `doneDays`, `filledDays`, `stillMissingDays` (the source answered without a price) and `failedDays` with a short reason and number per reason in `problems`. `state` is `Running`, `Waiting`, `Stopping`, `Completed`, `Stopped` or `EndedEarly`, and `message` says why a run waits or ended early. Texts are fixed: they hold no answer of a source, no key and no owner data.

**Which days.** The missing-day rule is the one of the monthly report, read once at the start; days marked as closed or accepted are therefore not asked for. Before each request the days are compared with the saved prices again, so a day that got a price meanwhile is left out. All sources answer with a range and count one call per symbol, so one request covers all days of a listing. It runs through today like a gap request (A11), so the answer can be remembered: a day that stays empty then has evidence for its cause in the report. When the first price in the answer is more than seven days after the first requested day, the history of the source is too short (Alpha Vantage). Only the period from that first price is then remembered, and the earlier days stay without a known cause. Prices of other days in the answer are not saved. An administrator's run does not wait for the 30 days of A11, but a symbol that failed less than 15 minutes ago is skipped (A4).

**Limits.** [StockPriceSeries](../../../code/FinanceManager.Application/Assets/Pricing/StockPriceSeries.cs) tells a used-up limit apart from a refused symbol, an error and an answer without prices. A limit that frees up within a minute (Twelve Data credits per minute, HTTP 429, one Alpha Vantage request per second) is waited for. A limit per request, as at Alpha Vantage, also slows down the rest of the run, because refused calls count towards its daily limit. EODHD keeps the [automatic retries](../concepts/integrations.md) of its client, so a refused EODHD call can be sent up to four times before the run waits. A daily limit ends the run, because a run that waits until tomorrow would block the next one and would not survive a restart. Starting it again later asks only for what is left. The listing at which a run ended or was stopped is not counted. A limit met by a run does not mark the symbol as failed, and a symbol paused because a regular update met the limit is still asked. Calls count towards the same [local budgets](../concepts/integrations.md#instrument-import-symbol-searches) as regular prices, so a large run can use up the calls of a source for that day.

**Other price updates.** The weekly and the startup update take one [turn](../../../code/FinanceManager.Application/Assets/Pricing/PriceUpdateTurn.cs) for their whole length, a run takes one per listing. An update therefore waits for at most one request of a run, and the run goes on after it. A price that a page asks for is not held back, except by the lock of the same listing (A3); while a run uses up the credits of a minute, such a request goes to the next source and does not ask the first one for that listing again for 15 minutes (A4).

**Restart and several servers.** The run is kept in memory. A restart ends it and forgets its status; the saved prices stay, and a new run asks only for the days that are still missing. Turns, the 409 answer, the status and the budgets belong to one process. The app runs as one instance; with more, each could have its own run. Prices would still be saved correctly (A15), but calls could be made twice.

Local measurement on PostgreSQL 17 in Docker on 2026-12-26, with the branch based on `880456b7c`, a source that answers at once and has no limit, 1,000 held listings with four neighbouring missing days each and about 82,000 other prices: 1,000 source calls, 11,011 database commands (about 11 per listing) and 8.3 to 8.9 seconds in two runs, of which about 0.5 seconds for the start. All 4,000 days were filled. With the default limit of 8 Twelve Data credits per minute the same run would mostly wait and would end at the 800 credits of a day.
