# Portfolio valuation and returns

[Architecture index](../README.md) · [Slices](README.md) · [4.3 Calculation separation](../04-solution-strategy.md#43-financial-calculation-separation) · [8.1 Financial semantics](../08-crosscutting-concepts.md#81-domain-and-financial-semantics)

**Answers:** what are the owner's holdings worth, what did they cost, and how did they perform over a period?

## In one picture

```mermaid
flowchart LR
    T[("Owner trades<br/>per listing")] --> H["Holdings<br/>Σ signed quantity as of a date"]
    T --> CB["InvestmentCapitalSeriesService<br/>replays Buy/Sell: weighted-average cost,<br/>fees in, trade-date FX"]
    H --> VAL["Valuation<br/>qty × price (assets slice)"]
    CB --> CAP["Capital series<br/>remaining cost basis"]
    VAL & CAP --> UGL["Unrealized gain/loss<br/>value − remaining cost"]
    T --> LEV["Benchmark level per day, from the first purchase<br/>chosen listing's price, or monthly inflation index<br/>interpolated between published months and continued<br/>at the last 12 months' average pace"]
    LEV --> BEN["Benchmark<br/>the capital replay in units of the level:<br/>buy: units += cost ÷ level · sell: units −= sold share<br/>value = units × level"]
    CB --> BEN
    T & BO[("Owner bond entries")] --> LED["PortfolioPeriodLedger<br/>native, typed movements"]
    LED --> MWR["MWR (XIRR)"]
    LED --> ATT["Attribution"]
    VAL --> MWR & ATT
    T & BO --> TF["TWR flow builder<br/>(own, not the period ledger)"] --> TWR["TWR"]
    DV["PortfolioDailyValuation<br/>investment + bond value per day"] --> TWR
    H --> FD["Fee drag<br/>positive ETF holdings,<br/>including unpriced funds"]
    H & BO & CA[("Owner cash")] --> DI["Diversification<br/>names of positive holdings<br/>per class"]
    DIV[("Dividend payments<br/>separate record: no effect on<br/>holdings, cost, value or returns")]
```

## How it works

### Valuation basis per holding

Reporting-currency totals and the trade holdings endpoint handle missing prices differently.

```mermaid
flowchart TB
    subgraph Agg["Point totals: GetHoldingValuesAsync<br/>(Assets distribution and appreciation)"]
        A1["Open holding"] --> A2{"GetPricePerUnitAsync<br/>(USD fallback allowed)"}
        A2 -->|"> 0"| A3["qty × price"]
        A2 -->|"≤ 0, valuation day before<br/>the listing's first quote"| A4["Remaining cost from the capital series<br/>'Not priced'"]
        A4 -->|"cost not convertible"| A6["Left out, reported as not converted"]
        A2 -->|"≤ 0 after the first quote"| A5["No value → position left out<br/>(GetUserValueByListingAsync keeps valued rows only)"]
    end
    subgraph Hold["Trade holdings endpoint: OwnerInvestmentHoldingsService"]
        H1["Open holding, last trade price and currency<br/>(missing trade prices recovered;<br/>minor units such as GBX → major currency)"] --> H2{"GetHoldingValuesInTargetCurrencyAsync<br/>(no USD fallback), per trade currency"}
        H2 -->|priced| H3["valueBasis = Market (0)"]
        H2 -->|"cost before first quote"| H4["valueBasis = PurchaseCost (1)"]
        H2 -->|"no value"| H5["valueBasis = LastTradePrice (2)<br/>open qty × last trade price, trade currency"]
    end
```

The `valueBasis` integer replaced the former `isPriced` flag on the holdings response. Because the totals path allows the USD fallback, a position whose FX is unknown can enter totals as a USD amount while the trade holdings endpoint returns its last trade price ([R4](../11-risks-and-technical-debt.md)).

### Holdings on Assets

The [Holdings card](../../../code/FinanceManager.Components/Features/Portfolio/Components/InvestmentHoldingCard.razor) keeps its saved `holdings` layout id. It requests `api/InvestmentValuation/HoldingPrices/{currencyId}/{date}` once per refresh. [HoldingPricesService](../../../code/FinanceManager.Application/Portfolio/Valuation/HoldingPricesService.cs) reads up to 200 open positions in listing id then bond id order, reports the omitted count and sorts the displayed positions by value. The selected end day closes a rolling year of 53 weekly slots. Each listing uses the last stored quote within each slot, with normal daily precedence. Neither purchase cost nor a previous week's quote fills an empty slot.

The service loads exchange rates once per currency over a common interval starting seven days before the earliest trade or chart day. Quotes use observation-day FX. Purchases use trade-day FX with the existing closing-rate fallback and weighted-average sale adjustment. Bonds use the accrued unit value of remaining lots already held on each sample day. Their reference is face value at closing FX. The last sample times open units supplies the displayed value. Only positions with a usable comparison contribute to the headline and percentage.

### Cost basis through buys and sells

```mermaid
stateDiagram-v2
    [*] --> Empty
    Empty --> Open : Buy — add qty, add cost incl. fee at trade-date FX
    Open --> Open : Buy — add qty and cost
    Open --> Open : partial Sell — remove the sold share of pooled cost
    Open --> Empty : final Sell — cost back to zero, series writes a closing zero
```

Trade-date FX falls back to the valuation date's rate when the trade-date rate is missing. A first quote changes only the current value, never the cost.

### Benchmark

The benchmark answers "what if the money in the Capital line had gone into X instead", where X is the listing the user chose or, by default, Polish inflation ("Capital + inflation").

- [InvestmentBenchmarkService](../../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentBenchmarkService.cs) supplies the benchmark's level on every purchase date and every shown day. `InvestmentCapitalSeriesService.GetIndexedCapitalSeriesAsync` then runs the same replay as the capital series with each cost divided by the level on its trade date, and prices the remaining units at each day's level. There is one implementation of cost, fees, FX and sales, so with an unchanged level both lines are equal.
- The replay always starts at the first purchase, and levels are always read up to today. The selected range only decides which days are returned, so a day has the same value in every range. The market value of the holdings plays no part.
- Only the benchmark listing's stored prices are read over the whole history. Exchange rates for them are read in one go for each run of needed days (shown days and purchase dates) at most eight days apart, and looked up alone for a purchase date far from the others; prices of the owner's holdings are not needed.
- When the levels do not reach back to the first purchase, or an exchange rate for a purchase date is missing, no value is returned. The response carries the reason (`InvestmentBenchmarkSeries.UnavailableReason`), which both charts show in place of the line. A price history found to be too short is remembered for five minutes: long enough not to download it again for every chart, short enough that a failed download, which looks the same, is soon retried.
- The exchange rate for a day is the latest one published on that day or in the seven days before it. This also holds for today. A shown day without one is left out of the line; a purchase date without one leaves no line at all. The rule depends on the day alone, so every range gives the same answer.
- The Transactions chart passes every listing ever traded in the currency, not only those held in the range, so the first purchase does not depend on the range either.

### Return calculations

| Measure | Inputs | Method | Service |
| --- | --- | --- | --- |
| Money-weighted return | `PortfolioPeriodLedger` movements, opening (negative) and ending (positive) valuation | XIRR, annualized | [PortfolioMoneyWeightedReturnService.cs](../../../code/FinanceManager.Application/Portfolio/Performance/PortfolioMoneyWeightedReturnService.cs) |
| Time-weighted return | `PortfolioDailyValuation` (investment + bond value per day; any unpriced day for an included position → `Unavailable`) and the service's own dated external flows | Per day: factor = (end value + bond withdrawals) ÷ (start value + other external flows); bond withdrawals count at the end of their day at the accrued value paid out, so a full redemption stays measurable; factors chain-linked, result = product − 1. Days with zero start, flow and end are skipped (for example before the first contribution); a negative value or non-positive adjusted start → `Unavailable`; no meaningful day → `InsufficientData` | [PortfolioTimeWeightedReturnService.cs](../../../code/FinanceManager.Application/Portfolio/Performance/PortfolioTimeWeightedReturnService.cs), [TimeWeightedReturnCalculator.cs](../../../code/FinanceManager.Domain/MoneyFlow/Services/TimeWeightedReturnCalculator.cs) |
| Attribution | `PortfolioPeriodLedger` movements (bond purchases at unit value, sales and redemptions at that day's accrued value, also used by MWR and TWR; the units kept after a partial sale keep accruing from their purchase, so the payout plus the kept value equals the value before the sale), opening/closing stock and bond value, FX | total change = closing − opening; market effect = total change − external cash − fees − FX (the residual). Calculated for each investment and bond, including those sold in the period; the totals are the sums of these rows | [PortfolioReturnAttributionService.cs](../../../code/FinanceManager.Application/Portfolio/Performance/PortfolioReturnAttributionService.cs) |
| Unrealized gain/loss | Valuation, remaining cost from `InvestmentCapitalSeriesService` | Value − remaining cost; neutral chip at zero | [AssetsServiceInvestment.cs](../../../code/FinanceManager.Application/MoneyFlow/Assets/AssetsServiceInvestment.cs) |

Each return service reports `Unavailable` / `InsufficientData` for missing inputs instead of a zero return. The valuation request sequence is in [§6.2](../06-runtime-view.md#62-investment-account-valuation-and-price-retrieval).

[PortfolioBondInputs](../../../code/FinanceManager.Application/Portfolio/Performance/PortfolioBondInputs.cs) excludes a bond for the whole return period when it has no readable rate or needs an unreadable rate while held. The filtered ledger drives opening and closing values, daily valuations, payments, sale proceeds, FX and attribution rows. Each result carries the omitted names in `MissingBonds`, even when no return is available. Both Assets cards save the names with their rendered figures. Older snapshots have no note until refreshed. Missing definitions, investment prices and exchange rates still prevent a complete return.

The Transactions [Asset appreciation read](../../../code/FinanceManager.Application/MoneyFlow/Assets/AssetAppreciationService.cs) uses the same pooled positions and remaining cost as unrealized gain/loss. It values each group in its listing currency, or the denomination for bonds. Minor quote units use their major currency. A group sums only positions with both a value and a cost basis. The response counts unavailable positions and positions valued at cost. It names bonds excluded because their rates are missing or unreadable. Bond charts preserve the subtotal of priced holdings and leave gaps on days with only unpriced holdings. Holdings are valued as of the selected date, and any trade recorded in a different currency still contributes to its listing's pool. The read loads the owner's capital-flow inputs once and shares them across currency groups through the inputs-taking overloads of `IInvestmentCapitalSeriesService` and `IInvestmentValuationService`.

For a single bond valuation day, each remaining FIFO lot uses its closing price. The domain applies the same rounded daily increment across each interval with a constant rate and capital, then falls back to daily calculation when decimal precision may change the result. Historical series still materialize daily values.

The per-currency [holdings value read](../../../code/FinanceManager.Application/Dashboard/TransactionHoldingsValueService.cs) takes its per-currency rows from that read. It adds one chart per visible currency held at any time in the range; a currency sold out by the range end gets an empty row and keeps its chart. Each chart uses only the positions in that currency. [AssetsServiceBond](../../../code/FinanceManager.Application/MoneyFlow/Assets/AssetsServiceBond.cs) sums value and principal from the same priced positions each day. Both lines have a gap when every held bond lacks a price. Investment charts use `IInvestmentValuationService`, `IInvestmentCapitalSeriesService` and `IInvestmentBenchmarkService`. [`HoldingsValueTimeline`](../../../code/FinanceManager.Application/Dashboard/HoldingsValueTimeline.cs) aligns the series by day and carries value and capital across missing days. A day with no capital that the value series omits counts as sold out: value 0. The benchmark reports every day or none, so it is never carried. It trims the leading days that have neither value nor capital. Every read stops at the same cutoff as the per-currency rows (now, for a range ending in the future), and the last point is carried to the range end.

`IInvestmentValuationService.GetDailyValuesAsync` returns one row per day and open listing for the combined Transactions [daily values](owner-ledger.md#transaction-log): the unconverted market value in the quote's currency or, before the first quote, the remaining purchase cost at the trade-date rates. It reads that cost in `strict` mode: a purchase never uses a rate published after it, and a listing has no cost while units bought without a recorded price are held, so the holding can be named instead of undervalued.

## Rules that must hold

| # | Rule | Where |
| --- | --- | --- |
| P1 | Historical purchase values convert from the trade's recorded currency; later listing enrichment never re-denominates a trade | [InvestmentTransactionValuationService.cs](../../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentTransactionValuationService.cs) |
| P2 | The period ledger only normalizes movements: no valuation, no FX, no return signs | [PortfolioPeriodLedger.cs](../../../code/FinanceManager.Application/Portfolio/Performance/PortfolioPeriodLedger.cs) |
| P3 | Minor-unit trade amounts (GBX) convert to the major currency with a fixed 0.01 factor | period ledger |
| P4 | Return measures (MWR, TWR, attribution) read the authenticated owner's pooled trades and bond entries; diversification also reads cash, fee drag lists positive ETF holdings, including those without a price (null value). Only priced funds with a known expense ratio contribute to weighted fees and projections | performance services |
| P5 | Return services report a missing price, FX rate or bond definition they detect as `Unavailable`/`InsufficientData`, never as a zero return. Scalar price wrappers and the USD fallback can still mask an FX gap upstream ([8.1](../08-crosscutting-concepts.md#81-domain-and-financial-semantics)) | return result types |
| P6 | Dividends never change quantities, valuations, returns, cash entries or the paycheck estimate | [DividendPaymentService.cs](../../../code/FinanceManager.Application/Portfolio/Dividends/DividendPaymentService.cs) |
| P7 | When any listing is held in the window, the valuation series writes the range-end day (even at zero), non-zero days and days valued partly at cost (`IsPriced = false`); a day whose only holding lacks a series price after its first quote can be missing. The Assets chart fills every missing day with zero, so a position sold mid-range drops to zero instead of being carried forward by bucketing | [InvestmentValuationService.cs](../../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentValuationService.cs), [AssetsServiceInvestment.cs](../../../code/FinanceManager.Application/MoneyFlow/Assets/AssetsServiceInvestment.cs) |
| P8 | A benchmark value depends only on the day, the trades up to it and the benchmark's levels, never on the selected range. Missing levels give no line and a reason, never an estimate from a later first level | [InvestmentBenchmarkService.cs](../../../code/FinanceManager.Application/Portfolio/Valuation/InvestmentBenchmarkService.cs) |

## Edge cases

| Situation | Behaviour |
| --- | --- |
| Holding bought before any quote exists | Valued at remaining cost, marked "Not priced" |
| Quote exists but today's FX is not yet published | Exact point totals omit the holding. The Investments value line can use the prior rate. The trade holdings endpoint returns qty × last trade price |
| No series price for a day after the first quote (for example no FX rate) | The Investments value chart skips the whole day, even for a mixed portfolio. The Assets total keeps the other holdings and marks the day as not priced |
| Benchmark listing's prices or the inflation figures start after the first purchase | No benchmark line; the chart says why |
| Historical FX unknown | A USD fallback amount can enter totals ([R4](../11-risks-and-technical-debt.md)) |
| Zero-price trade | Quantity change recorded; no principal movement |
| Bond bought again later | Only the new lot starts at unit value. Earlier lots keep their accrued value, even after maturity ([8.1](../08-crosscutting-concepts.md#81-domain-and-financial-semantics)) |
| Part of a bond sold or redeemed | The sale consumes the oldest purchases first and pays the value the position loses. Remaining lots continue to accrue from their purchase dates ([#1253](https://github.com/avresial/FinanceManager/issues/1253)) |
| Only dividends remain | Assets page stays available; card publishes `TransactionsChanged` to refresh navigation |
| Per-currency holdings value read (`HoldingsValueByCurrency`, no longer used by the Transactions page) with positions in several currencies during the range, including closed ones | Per-currency rows only, with a note that the chart needs one currency, even when the filter selects one of those currencies |

## Code map

| Layer | Where |
| --- | --- |
| Components | `Features/Portfolio` (cards, dividend history, typed clients), `Features/Dashboard/Components/Pages/AssetsPage.razor` |
| Api | `Features/Portfolio/Controllers/InvestmentValuationController.cs` (`api/InvestmentValuation/...`), `Features/Portfolio/Dividends` (`api/dividends`) |
| Application | `Portfolio/Valuation`, `Portfolio/Performance`, `Portfolio/FeeDrag`, `Portfolio/Dividends`, `MoneyFlow/Assets/AssetsServiceInvestment.cs` |
| Domain | `MoneyFlow/Services` (XIRR, TWR calculators), `MoneyFlow/Entities` (result types), `Portfolio/Dividends` |
| Infrastructure | `Features/Transactions/Investments/Repositories` (valuation, capital-flow and holdings inputs), `Features/Portfolio/Dividends/Repositories` |

## Tests that prove it

- Performance: `PortfolioPeriodLedgerTests`, `PortfolioMoneyWeightedReturnServiceTests`, `PortfolioTimeWeightedReturnServiceTests`, `PortfolioReturnAttributionServiceTests`, `PortfolioReturnConsistencyTests`, `XirrCalculatorTests`, `TimeWeightedReturnCalculatorTests`.
- Valuation: `InvestmentValuationServiceTests`, `InvestmentBenchmarkServiceTests`, `InvestmentTransactionValuationServiceTests`, `InvestmentValuationControllerTests`, `InvestmentCapitalSeriesRegressionTests`, `PooledBondValuationTests`, `PooledBondSalesTests`.
- Per-currency holdings value read: `TransactionHoldingsValueServiceTests`, `HoldingsValueTimelineTests`, `TransactionHoldingsValueTests`.
- Other measures: `FeeDragServiceTests`, `FeeDragCardTests`, `DiversificationServiceTests`, `DividendPaymentServiceTests`, `OwnerDividendsControllerTests`.

## Detailed rules

### Shared movement ledger

[PortfolioPeriodLedger](../../../code/FinanceManager.Application/Portfolio/Performance/PortfolioPeriodLedger.cs) shares normalized movements between return calculations while preserving quantity changes separately. This avoids making the ledger responsible for valuation, FX, or return signs. See [solution strategy](../04-solution-strategy.md#43-financial-calculation-separation) for interpretation boundaries.

### Dividend history and Assets-page valuation

The Assets page renders [DividendPaymentHistory](../../../code/FinanceManager.Components/Features/Portfolio/Components/DividendPaymentHistory.razor) as its Dividend income card. Its [typed client](../../../code/FinanceManager.Components/Features/Portfolio/HttpClients/DividendPaymentHttpClient.cs) calls the owner-scoped [OwnerDividendsController](../../../code/FinanceManager.Api/Features/Portfolio/Dividends/Controllers/OwnerDividendsController.cs) (`api/dividends`). [DividendPaymentService](../../../code/FinanceManager.Application/Portfolio/Dividends/DividendPaymentService.cs) enforces ownership, historical dates, positive cash amounts and supported payout currencies. [DividendPaymentRepository](../../../code/FinanceManager.Infrastructure/Features/Portfolio/Dividends/Repositories/DividendPaymentRepository.cs) stores a separate ledger and returns bounded pages ordered by payment date and id. The owner's traded listings and previously recorded dividend listings populate the holding choices, including sold holdings. Listing deletion remains restricted while dividend records reference it.

The first page includes the owner's total from 1 January through today (UTC), independent of page size and the Assets range selector. SQL groups payments by date and currency. [MoneyFlowRateCache](../../../code/FinanceManager.Application/MoneyFlow/Balances/MoneyFlowRateCache.cs) supplies one series per currency pair within this year, carrying prior rates forward only. The total omits payments with an unknown currency or missing rate and reports their count. An unknown preferred currency makes the total unavailable. Later pages only extend the list. Each row keeps the original amount and currency for editing. A confirmed deletion hides the row while Undo is available. The [first-page snapshot](../concepts/ui-snapshots.md) refreshes after a committed change.

Guest examples show the [desktop list](../concepts/screenshots/dividends-1440-light.png), [phone list](../concepts/screenshots/dividends-390-dark.png) and [edit form](../concepts/screenshots/dividends-edit-390-dark.png).

The Assets page also displays investment value alongside capital and the configured benchmark, with an all-time unrealized gain measured against the pooled cost basis of the open positions as of the range end; the chip is neutral at zero and hidden when no position is open. The valuation API serves the investment-only capital series, which tracks the remaining cost basis and therefore falls when positions are sold, so bond contributions are excluded from this overlay. Net worth, assets history and distribution, and Investments value use the market quote for each valuation date. Before a listing has a quote, they include its remaining weighted-average purchase cost and mark it “Not priced”. A holding whose purchase cost cannot be converted at all is left out of the totals and reported as not converted instead. Buys include fees and use trade-date FX, falling back to the valuation date’s rate when the trade-date rate is missing, and sales remove the corresponding share of pooled cost. The unrealized gain of a priced holding uses the same remaining cost, so after a partial sale it no longer averages every buy, and a first quote changes only the current value. `AssetsServiceInvestment.HasAssets` also counts recorded dividends, and the dividend card publishes `TransactionDataSynchronizationService.TransactionsChanged` after every create, edit and delete so cached state refreshes. The transaction existence check counts dividends too, so the Assets page keeps its cards, instead of its empty state, when only dividends remain.
