# Money flow and net worth

[Architecture index](../README.md) · [Slices](README.md) · [8.1 Financial semantics](../08-crosscutting-concepts.md#81-domain-and-financial-semantics) · [Owner ledger](owner-ledger.md)

**Answers:** where does the owner's money go, how much do they save, and what are they worth?

## In one picture

```mermaid
flowchart LR
    subgraph Reads["Owner readers (owner ledger slice)"]
        POS["GetPositions / GetValueRange<br/>cash · bonds"]
        LE["GetLabeledEntries<br/>entries + label ids"]
        RC["GetRecurringCandidates"]
    end
    SL["'Salary' label<br/>(looked up by name)"]
    CAT["Spending-necessity classifications<br/>on shared labels (Investment, essential, want …)"]
    POS --> NW["Net worth · assets · liabilities · balances"]
    INV["Investment valuation<br/>(portfolio slice)"] --> NW
    LE --> LV["Money by label"]
    LE --> SR["Savings rate"] & IR["Investment rate"] & ED["Expense distribution"] & ES["Essential spending"] & PAY["Paycheck estimator"]
    SL --> SR & IR & PAY
    CAT --> SR & ED & ES & LV
    TR[("Owner trades<br/>signed amount + fee")] --> IR
    INV --> PAY
    BV["Pooled bond value"] --> PAY
    RC --> REC["Recurring payments"] --> FC["Cash-flow forecast"]
    POS --> FC
```

## How it works

### Money by label

[LabelsValueService](../../../code/FinanceManager.Application/MoneyFlow/LabelsValue/LabelsValueService.cs) reads negative cash entries from the first UTC day of the month through the dashboard end date, inclusive. The dashboard’s rolling start date does not apply. [DashboardCashReads](../../../code/FinanceManager.Application/Dashboard/DashboardCashReads.cs) reuses the Expense distribution outflows when they cover that month for the same owner, reader and cutoff.

The same classification rule as Savings rate excludes investment payments. A foreign payment uses the posting-day rate or the last available earlier quote, with a seven-day lookback before the month. [MoneyFlowRateCache](../../../code/FinanceManager.Application/MoneyFlow/Balances/MoneyFlowRateCache.cs) loads one series per pair. A payment with no usable rate is omitted. The overview lists affected codes in `LabelsSkippedCurrencies`, and the standalone endpoint uses the skipped-currencies header.

Each converted payment rounds to cents once, with ties away from zero. Distinct labels receive equal whole-cent shares and any leftover cents go one each to the lowest label IDs. `GetLabelsValue` returns positive shares grouped by label, largest first. The unlabelled row has a null ID. `GetLabelPayments` repeats the allocation and fetches only the owner’s matching payment details on demand. The dialog shows the share and, for split payments, the full converted amount.

Guest examples show the [desktop list](screenshots/money-by-label-third-light.png) and [phone list](screenshots/money-by-label-phone-dark.png).

### Net worth composition

```mermaid
flowchart LR
    C["Cash per currency"] --> FX["Valuation-date FX"]
    B["Accrued bond lots"] --> FX
    I["Open shares × native quote"] --> FX
    FX --> SUM(("+"))
    P["Before first quote: remaining cost<br/>in requested currency"] --> SUM
    SUM --> NW["Net worth, rounded to 2 dp"]
```

Net worth and Closing balance value the owner's cash, accrued bond lots and quoted holdings in the settings currency on each valuation date. Single-day net worth requests rates starting seven days earlier for cash, bonds and quoted investments. Only the valuation day contributes amounts. Missing conversions still populate the series caller’s skipped currencies. The [ledger walk](owner-ledger.md#read-path-positions-and-daily-series) carries balances across days without transactions. [MoneyFlowConversion](../../../code/FinanceManager.Application/MoneyFlow/Balances/MoneyFlowConversion.cs) shares the request's daily rate series with Net cash flow. Minor units such as GBX convert via their major currency. A holding uses its latest native quote, so a USD fallback from another portfolio view cannot enter a total labelled PLN. Until the first quote, the existing remaining-cost estimate is already in the requested currency. A held bond with no usable rate is omitted from valuation and reported by name. Closing balance and net-worth series mark affected points as unpriced. The numeric net-worth responses report omitted bonds in the `X-Missing-Bonds` header.

**Why the change in Closing balance can differ from Net cash flow.** Holding 10 USD at 4 PLN per USD adds 40 PLN to the balance. If the rate moves to 5, the same holding is worth 50 PLN. Closing balance rises by 10 PLN with zero cash flow. Interest and market price movements can also change the balance.

### Savings rate for one month

```mermaid
flowchart TB
    E["All owned cash entries in the month<br/>(with their label ids, possibly none)"] --> CHK["Two independent checks per entry"]
    CHK --> S{"Has the Salary label?"}
    CHK --> O{"Outflow?"}
    S -->|yes| FX
    O -->|yes| FX{"Entry currency = requested?"}
    S & O -->|"both no"| IGN["Ignored"]
    FX -->|yes| ADD
    FX -->|"no: posting-date FX"| RT{"Rate known?"}
    RT -->|no| ERR["InvalidOperationException<br/>(no silent zero)"]
    RT -->|yes| ADD["Add converted amount"]
    ADD --> SAL["Salary += signed amount<br/>(if Salary)"]
    ADD --> INV["Invested += |amount|<br/>(outflow whose resolved classification is Investment)"]
    ADD --> SP["Spending += |amount|<br/>(every other outflow; a negative Salary entry<br/>also lowers Salary)"]
    SAL & SP & INV --> R{"Salary above 0?"}
    R -->|no| NO["No rate for the month"]
    R -->|yes| RATE["Rate = (salary − spending) / salary<br/>Left = salary − spending − invested<br/>both may be negative"]
```

The resolved classification is the most frequent spending-necessity value across the entry's labels; a tie resolves to none, so such an outflow counts as spending ([FinancialLabelClassificationCatalog.cs](../../../code/FinanceManager.Domain/Labels/Entities/FinancialLabelClassificationCatalog.cs)).

The Assets card **How much you invest** calls [GetMonthlyInvesting](../../../code/FinanceManager.Api/Features/MoneyFlow/Controllers/MoneyFlowController.cs) for the signed-in owner. [MonthlyInvestingService](../../../code/FinanceManager.Application/MoneyFlow/InvestmentRate/MonthlyInvestingService.cs) groups priced purchases less sales, including fees, and signed bond units at face value by UTC posting month. Interest, capitalisation and unpriced movements add no principal. The service uses one FX range per major currency with a seven-day lead-in. It skips and names currencies without a rate on or before the posting day.

The twelve months end with this month to date. The average includes gaps and negative months from the later of the first investment and the window start. The streak counts consecutive positive months shown, ignoring the current month only while it has no activity. An empty window produces an empty card. The card needs no salary.

The Assets card **Investment rate** divides those same monthly amounts by the salary from `GetMonthlySavingsRate`, so each number matches the card that also shows it: How much you invest and What you keep. Months without a salary above zero have no rate and stay out of the average. The [model](../../../code/FinanceManager.Components/Features/Dashboard/Models/InvestmentRateCardModel.cs) does this arithmetic in the browser.

The investment rate API (`GetInvestmentRate`, `GetMonthlyInvestmentRate`) remains available to older clients and is not what the card shows: it leaves out bonds. It uses the same Salary label for income, but its outflow side is signed trade amounts: buys add quantity × price + fee, sells subtract quantity × price and add the fee, each at trade-date FX. In the net cash flow, a bond purchase counts its unit value and a sale or redemption the accrued value paid out ([PooledBondSales.cs](../../../code/FinanceManager.Application/Transactions/Bonds/Valuation/PooledBondSales.cs)); where the payout cannot be determined it counts the principal. Inflow, outflow and net cash flow convert every cash and bond flow into the requested currency at its posting-date rate ([MoneyFlowConversion.cs](../../../code/FinanceManager.Application/MoneyFlow/Balances/MoneyFlowConversion.cs), rates carried across non-publishing days, minor quote units through their major currency, each series loaded once per request and shared by the cash and bond legs through [MoneyFlowRateCache.cs](../../../code/FinanceManager.Application/MoneyFlow/Balances/MoneyFlowRateCache.cs)), so a purchase funded from cash in the same currency nets to zero; a currency with no rate in the range is left out and logged. Bond capital counts principal only. The investment rate API sums salary as stored.

The [paycheck estimator](../../../code/FinanceManager.Application/MoneyFlow/InvestmentPaycheck/InvestmentPaycheckEstimatorService.cs) values the owner's bonds on the valuation day and converts each Salary entry on its posting day. They share one FX range per currency covering the completed months (default three, capped at 120), a week of prior quotes and the valuation day. A later quote cannot backfill a missing earlier rate. The investment balance reads the same week of prior quotes, so the last known rate values foreign holdings until today's rate is published; holdings without any rate in that week are excluded. The response names omitted currencies or unknown ids and averages only months with converted salary entries. The Assets card calculates each monthly payout locally from the returned portfolio total. See `InvestmentPaycheckEstimatorServiceTests` and `AssetsControllerTests`.

The dashboard's What you keep card shows this split for the current month and for the last 12 months. The longer period starts at the first month with a salary, is named after the months it covers, and leaves out months without a salary.

### Cash-flow forecast

```mermaid
flowchart LR
    H["Last 30 days of pooled cash<br/>(GetValueRange + OwnerLedgerWalk)"] -->|"each currency at<br/>the rate of the day"| HS["Historical series"]
    HS -->|"last point"| CB["Current balance"]
    RD["Recurring detector flows"] --> FL{"Muted, cancelled, or next<br/>date not after today?"}
    FL -->|yes| DROP["Excluded"]
    FL -->|no| EX["Expected occurrences up to the horizon<br/>each currency at the latest known rate"]
    CB --> FS["Forecast = current balance<br/>+ expected occurrences, for 30 / 60 / 90 days"]
    EX --> FS
    NR["Currency without a rate:<br/>left out and named in SkippedCurrencies"] -.-> HS & EX
```

The forecast converts its balances with the same code as net worth ([HeldBalanceAmounts.cs](../../../code/FinanceManager.Application/MoneyFlow/Balances/HeldBalanceAmounts.cs), [MoneyFlowConversion.cs](../../../code/FinanceManager.Application/MoneyFlow/Balances/MoneyFlowConversion.cs)), so its starting balance is the converted cash total of that day. Expected payments use the latest known rate like the Subscriptions page, including its stored-rate fallback and provider time limit ([RecurringAmountConverter.cs](../../../code/FinanceManager.Application/Labels/RecurringTransactions/RecurringAmountConverter.cs)). Amounts are converted first and rounded after. A currency whose balance is left out is left out of the expected payments too.

#### The Cash flow forecast page

```mermaid
flowchart LR
    R["Forecast response<br/>or saved snapshot"] --> T["ForecastTimeline<br/>days, answer, months, rows"]
    T --> P["ForecastPlot<br/>step line, texts that fit"]
    T & P --> V["ForecastTimelineView<br/>keeps the chosen day"]
    V --> W["Content from 952px:<br/>one row per PatternId,<br/>a mark per payment day"]
    V --> N["Narrower:<br/>payments by date under months"]
```

[ForecastTimeline.cs](../../../code/FinanceManager.Components/Features/MoneyFlow/Models/ForecastTimeline.cs) works out everything the page says, without UI: periods below zero, the lowest days, the income that ends them, months and rows. Balances are the points of the forecast series and are never added up again in the browser. Rows are per `PatternId`, so two payments with one name stay apart; the row shows the first amount, because the service forecasts one amount per pattern. A saved forecast of an earlier day does not call its first day today.

[ForecastPlot.cs](../../../code/FinanceManager.Components/Features/MoneyFlow/Models/ForecastPlot.cs) draws the step line and decides which balances are written on it. It does so once, for the narrowest wide layout ([ForecastPlotLayout.cs](../../../code/FinanceManager.Components/Features/MoneyFlow/Models/ForecastPlotLayout.cs)): what fits there also fits wider, so the browser measures nothing. The styles repeat those sizes in rem; change both together.

Both layouts are in the page and a container query on the content width shows one of them. The day is chosen with one native slider, a click on a day of the chart, or a payment. The page has no JavaScript of its own.

### Recurring payments and their currency

```mermaid
flowchart LR
    C["Cash entries of the last 25 months<br/>with their currency"] --> G["Detect series<br/>separately per currency"]
    G --> P["Join a new price<br/>to the series it continues"]
    H["One more year and 5 days"] -.->|"only to keep a yearly series<br/>that changed its price"| P
    P --> S["Match stored subscriptions<br/>(id, muted, cancelled, flagged)"]
    S -->|"no currency asked"| A["Original amounts<br/>(price alerts)"]
    S -->|"currencyId"| R{"Rate known?"}
    R -->|yes| V["Charge: rate of its day<br/>Expected, monthly, yearly: latest rate<br/>Price change: found first, then converted"]
    R -->|no| O["Keeps its own currency,<br/>left out of the totals and named"]
    S --> F["Forecast: same series and states,<br/>stores nothing, latest known rate"]
```

Payments in different currencies never form one subscription. [RecurringAmountConverter.cs](../../../code/FinanceManager.Application/Labels/RecurringTransactions/RecurringAmountConverter.cs) loads one rate series per currency, from seven days before its first charge to today, and none for the requested currency itself. A day without a rate uses the last one before it; a charge from before the first known rate keeps its original currency. Every amount in the response carries its currency, and a converted one also its original amount, so the browser never labels an amount itself.

A provider that does not answer must not hold up the page or the card. Stored rates come first, and provider lookups of one request share an [ExchangeRateLookupLimit.cs](../../../code/FinanceManager.Domain/Currencies/Services/ExchangeRateLookupLimit.cs) of five seconds over all currencies: each provider gets half of what is left, newest days first, and what arrives is stored, so the next load continues from there. [RecentProviderFailures.cs](../../../code/FinanceManager.Application/Currencies/ExchangeRates/RecentProviderFailures.cs) keeps a failed provider out of such lookups for three minutes, after a timeout for every pair and after an error for that pair. It is separate from the [cache of confirmed missing rates](../08-crosscutting-concepts.md) and sits below the stored rates. Historical misses are rechecked on demand after 60–120 days so later corrections can be picked up. Lookups without a limit (dashboard, charts, prices) keep their own entries in the same class, described in [the runtime view](../06-runtime-view.md); they never read what a limited lookup noted, which gives up sooner and on less evidence, while limited lookups honour theirs. If the whole range has no rate, the newest stored one is used, however old. A cancelled request stays a cancellation. The browser asks with `includeIncome=false`, so no rate is requested for a currency that only income has.

A stored subscription has its currency in `RecurringSubscriptions.Currency`, next to the merchant key and the amount, and all three are part of its unique key per user. Null means the row was saved before currencies were told apart: it matches any currency, gets the currency of its longest-running series on the first read, and passes its muted, cancelled and flagged state to a second series it had covered. A second, filtered unique index keeps rows without a currency as unique as before ([RecurringSubscriptionConfiguration.cs](../../../code/FinanceManager.Infrastructure/Persistence/Configurations/RecurringSubscriptionConfiguration.cs), [migration](../operations/migrations.md#subscription-currency-1319)). Ids never change; a new id includes the currency only when the usual one is taken.

[SimilarMerchants.cs](../../../code/FinanceManager.Application/Labels/RecurringTransactions/SimilarMerchants.cs) compares each pair of different names once per analysis and checks for cancellation before each batch of comparisons for a name. The [comparer](../../../code/FinanceManager.Application/Labels/RecurringTransactions/MerchantNameComparer.cs) skips pairs whose lengths or character counts rule out a match and uses bit-parallel Levenshtein distance for the remaining pairs. Later steps look only at payments from similar merchants. The number of pairs grows quadratically with the number of distinct names ([measurements](../../performance/recurring-detection/README.md)).

### A subscription that changes its price

Grouping keeps amounts within 5% of each other, so a larger price change splits a subscription into an old series that ends and a new one that starts. [RecurringPriceChanges.cs](../../../code/FinanceManager.Application/Labels/RecurringTransactions/RecurringPriceChanges.cs) joins the two as a separate step after grouping, for expenses only. The first charge at the new price is enough. All of this must hold:

- the old series is steady and on schedule, and the new charge is in the same currency, between half and double the old price;
- it lands where the next charge was expected, within the tolerance of the schedule, and is the merchant's only charge there that belongs to no other running subscription;
- the new price was not charged alongside the old one, and no other subscription of the merchant, including one that already changed its price, is waiting for a charge there;
- the old price is not charged later. The one exception is a return to it, a second price change: the new price was charged at least twice, then ended, and the old one came exactly where the next charge was expected;
- at least 75% of what the merchant charged in that price range since the series began is regular. Without this, an unrelated purchase at a shop often lands on the expected date of a subscription that has ended.

Anything else stays apart. A joined series reports the old price as previous and the new one as last. Its monthly and yearly cost, its expected payments and the forecast use the new price only. A series without such a change is not touched.

The joined series keeps the stored row, id and choices of the old price, and the row then takes the new amount. No stored row is ever deleted or merged ([SavedSubscription.cs](../../../code/FinanceManager.Application/Labels/RecurringTransactions/SavedSubscription.cs)):

- a row already saved at the current price, from before this rule existed, keeps the series with its own id and choices; rows at older prices stay as they are;
- the exception is a row made at that price while the series has had fewer charges there than a new subscription needs. It belongs to another plan that ended, so the older row follows the change. The unique index allows one row per merchant, amount and currency, so the other row moves by 0.01.

One case stays unsolved: once the new price has enough charges, an ended plan's row and one from before this rule look the same, and the row at the current price keeps the series.

If a joined charge turns out to be a one-off, because the old price is charged again, the series finds its row by the id made from its original price.

### When a price alert fires

A price alert remembers, for every subscription it covers, the date of the last payment it has checked. The comparison starts there, so a change is new when its first charge is later than that payment, no matter how old the charge was when it was imported ([SubscriptionPriceChangeConditionEvaluator.cs](../../../code/FinanceManager.Application/Alerts/Services/Conditions/SubscriptionPriceChangeConditionEvaluator.cs)):

- a joined price change compares the last price with the price at the last checked payment. Two changes in one import give one alert with the whole change (40 → 46 → 52 is 40 → 52), and a price that went up and back gives none;
- amounts within 5% are not joined, so only the last two payments are compared;
- a last payment that was already checked has nothing new, so adding a missing older payment does not fire;
- a subscription without a remembered payment (a new alert, the first check after the update) also compares the last two payments, and only when the last one is at most a month old;
- a reported change stays triggered until the subscription's next payment and does not fire again.

Turning the alert on or off, or choosing another subscription, clears the memory when the alert is saved, so it starts like a new one. Another threshold or operator keeps it: a reported change is not repeated, and one that did not match is compared with the new condition.

Amounts are compared in the currency of the charges. The memory is kept in the alert's existing `LastTriggeredConditionFingerprint` column ([CheckedSubscriptions.cs](../../../code/FinanceManager.Application/Alerts/Services/Conditions/CheckedSubscriptions.cs)), also while the alert is healthy. Its 1,000 characters hold 98 subscriptions, or 61 to 70 reported changes for prices below 604,661.76, which are stored first. When some do not fit, the alert does not fire for subscriptions it does not remember, as it may have reported them already. Subscriptions that are not listed at the moment, for example because their payments are not imported yet, stay remembered.

An evaluation of any alert type saves only the trigger columns, and only while the stored status, fingerprint and `UpdatedAt` are the ones it read ([FinancialAlertRepository.cs](../../../code/FinanceManager.Infrastructure/Features/Alerts/Repositories/FinancialAlertRepository.cs)). A slow evaluation therefore cannot undo an edit or a newer trigger; what it saw is found again by the next one. Guest accounts run on the in-memory provider, where a lock keeps the check and the save together.

### A yearly price change and older history

Every series is judged on 25 months, which hold two yearly charges. A price change needs two charges at the old price and one at the new, so a yearly one would be lost a month after it was found. [RecurringYearlyHistory.cs](../../../code/FinanceManager.Application/Labels/RecurringTransactions/RecurringYearlyHistory.cs) therefore loads one more year and the five days of schedule tolerance (about 37 months), analyses the 25 months exactly as before, and looks at the older charges only for merchants with charges three years in a row. A series from that second look is added only when all of this holds:

- it is a yearly expense that changed its price, and the 25 months hold fewer than two charges at the old price;
- the 25 months before the first charge at the new price already showed the change, so older history keeps a series but never finds one;
- its last two charges are in the current 25 months, so an overdue one ends when a yearly subscription without a price change does;
- none of its charges belongs to another series. The one exception is a yearly series at the new price that is part of it, which it replaces, so a stored row that still has the old price is found.

Income and all other series never see the older charges.

## Rules that must hold

| # | Rule | Where |
| --- | --- | --- |
| M1 | Net cash per currency counts as an asset above zero and as a liability below zero; there is no FX netting across currencies | [NetWorthService.cs](../../../code/FinanceManager.Application/MoneyFlow/NetWorth/NetWorthService.cs), [LiabilitiesService.cs](../../../code/FinanceManager.Application/MoneyFlow/NetWorth/LiabilitiesService.cs) |
| M2 | Classifications come from the shared label catalog; entries carry label ids only | [SavingsRateService.cs](../../../code/FinanceManager.Application/MoneyFlow/SavingsRate/SavingsRateService.cs) |
| M3 | Savings rate: no rate without a positive salary; negative savings stay negative | savings-rate service |
| M4 | Reads include entries through the UTC as-of instant; daily chart dates are bucket labels | [CurrencyBalanceService.cs](../../../code/FinanceManager.Application/MoneyFlow/Balances/CurrencyBalanceService.cs) |
| M5 | Both read the owner's pooled cash regardless of former accounts: the forecast seeds from the full balance, recurring detection judges non-zero entries of the last 25 months, and older ones, up to about 37 months, only for yearly price changes | [CashFlowForecastService.cs](../../../code/FinanceManager.Application/MoneyFlow/CashFlowForecast/CashFlowForecastService.cs) |
| M6 | Plan levels cap only the entry count (cash, bond and trades) | `UserPlanVerifier` |
| M7 | Inflow, outflow and net cash flow convert every cash and bond flow at its posting-date rate into the requested currency, so a same-currency purchase funded from cash nets to zero | [MoneyFlowConversion.cs](../../../code/FinanceManager.Application/MoneyFlow/Balances/MoneyFlowConversion.cs) |
| M8 | Subscription totals add amounts in the preferred currency only, and an exchange rate alone is never a price change | [SubscriptionMonth.cs](../../../code/FinanceManager.Components/Features/Labels/Models/SubscriptionMonth.cs), [RecurringTransactionResult.cs](../../../code/FinanceManager.Domain/Labels/Entities/RecurringTransactionResult.cs) |
| M9 | The only `Salary` label (any letter case) cannot be renamed or deleted; the API answers 409 with the reason | [FinancialLabelController.cs](../../../code/FinanceManager.Api/Features/Labels/Controllers/FinancialLabelController.cs), [WellKnownFinancialLabels.cs](../../../code/FinanceManager.Domain/Labels/Entities/WellKnownFinancialLabels.cs) |
| M10 | Two labels cannot get the same name, ignoring letter case and surrounding spaces; the API answers 409 with the reason and stores names trimmed. The database has no unique index | [FinancialLabelNames.cs](../../../code/FinanceManager.Domain/Labels/Entities/FinancialLabelNames.cs), [FinancialLabelController.cs](../../../code/FinanceManager.Api/Features/Labels/Controllers/FinancialLabelController.cs) |
| M11 | Assets and Liabilities are linked only for someone who has ever had one: a liability when a currency's pooled cash ended any UTC day below zero, an asset when one ended a day above zero or any bond entry, trade or dividend is recorded. `HasAssets` and `HasLiabilities` answer for today only | [WealthHistoryService.cs](../../../code/FinanceManager.Application/MoneyFlow/NetWorth/WealthHistoryService.cs) |

## Edge cases

| Situation | Behaviour |
| --- | --- |
| The `Salary` label is missing from an existing database | Savings and investment rate behave as when no salary was recorded. Adding the label, or renaming another one to `Salary`, restores it |
| An older database holds labels with the same name | Automatic labelling, transaction rules and the demo data use the one with the lowest id. The duplicates can be renamed or removed |
| Loan repayments without a recorded disbursement | Cash in that currency can go negative and shows as a liability |
| Owner holds several cash currencies | Net worth and Closing balance convert each balance at the valuation date, and so does each day of the forecast's history |
| A currency has no rate in the selected range | Omit and log affected amounts. The overview identifies the currencies separately in `NetWorthSkippedCurrencies`, `ClosingBalanceSkippedCurrencies` and `NetCashFlowSkippedCurrencies`. A held currency may affect the first two without any flow. Standalone series keep their JSON arrays and carry codes in the optional `X-Skipped-Currencies` header. The cards cache these codes with each series and clear the note when rates return. |
| A currency has no rate in the forecast's 30-day history | Its balance and payments are left out, `CashFlowForecast.SkippedCurrencies` lists it, and the card and page name it. The rest of the forecast still shows. A currency that only payments have falls back to its newest stored rate first |
| Cash whose currency is unknown | Left out of net worth, the forecast and the subscription totals, and logged by the first two. It has no code to name |
| A subscription's currency has no rate to the preferred one | It is shown in its own currency, and the Subscriptions page and dashboard card name the currency their totals leave out |
| One merchant charges similar amounts in two currencies | Two subscriptions, also in the forecast, which counts each by its own state and converts each from its own currency |
| A subscription's price changes by more than 5% | One subscription at the new price from its first charge, and one price alert, also when an import brings several charges at the new price ([when it fires](#when-a-price-alert-fires)). While it is ambiguous whether a charge is the new price, the old series stays as it is and expects its next payment until it expires |
| Rate providers do not answer | Amounts convert at the last stored rate, without a note that it is old. Only a currency without any stored rate keeps its original amounts |
| Irregular purchases at one merchant that happen to have similar amounts | Not recurring. A steady amount (at least half of consecutive charges identical) on schedule (at least 70% of dates within 5 days of the expected date, for weekly 2 days, or 1 when the amount varies) is enough alone. A steady amount off schedule also needs a merchant whose purchases are at least 75% regular; a varying amount must keep the schedule and needs either such a merchant or twice the minimum occurrences. Income skips these checks ([RecurringPatternDetector.cs](../../../code/FinanceManager.Application/Labels/RecurringTransactions/RecurringPatternDetector.cs)) |
| Subscriptions calendar, a past day without an imported charge | Stays empty even when the cadence expected a payment: past days show recorded charges only, and expected ones start today ([SubscriptionMonth.cs](../../../code/FinanceManager.Components/Features/Labels/Models/SubscriptionMonth.cs)) |
| Outgoing transfer to own savings or a broker | Counted as spending unless labelled with an Investment classification |
| Payments and income of one day, imported in any order | They net before the day counts as a past liability, as on the Liabilities chart |
| Labels on bonds or trades | Not used by spending analytics, which are cash-only |

## Code map

| Layer | Where |
| --- | --- |
| Components | `Features/MoneyFlow`, `Features/Dashboard` cards (what you keep, forecast, net worth) |
| Api | `Features/MoneyFlow/Controllers` (assets, liabilities, forecast, spending, unconverted currencies, money flow) |
| Application | `MoneyFlow/*` (NetWorth, Balances, Assets, SavingsRate, InvestmentRate, InvestmentPaycheck, Spending, LabelsValue, CashFlowForecast), `Labels` (recurring detection) |
| Domain | `MoneyFlow/Entities`, `Labels` (classification catalog), `Transactions/Shared/OwnerLedgerWalk.cs` |
| Infrastructure | cash transaction reader (`GetLabelTotals`, `GetLabeledEntries`, `GetRecurringCandidates`), cash/bond readers (`GetPositions`, `GetValueRange`, and `GetDailyChanges` for cash) |

## Tests that prove it

- `WealthHistoryServiceTests`, `WealthHistoryControllerTests`, `CashDailyChangesTests`, `MainLayoutTests`.
- `NetWorthServiceTests`, `LiabilitiesServiceTests`, `BalanceServiceTests`, `BondBalanceServiceTests`, `MoneyFlowConversionTests`, `CurrentBalanceReconciliationTests`, `UnconvertedCurrencyServiceTests`.
- `SavingsRateServiceTests`, `SavingsRateTests`, `InvestmentRateServiceTests`, `MonthlyInvestingServiceTests`, `MonthlyInvestingCardTests`, `InvestmentRateCardTests`, `InvestmentPaycheckEstimatorServiceTests`, `LabelsValueServiceTests`, `CurrencyEssentialSpendingServiceTests`.
- `ForecastTimelineTests`, `CashFlowForecastPageTests`, `CashFlowForecastServiceTests`, `CashFlowForecastControllerTests`, `RecurringTransactionDetectorServiceTests`, `RecurringTransactionCurrencyTests`, `RecurringRateRequestTests`, `ExchangeRateLookupLimitTests`, `SqliteRecurringSubscriptionTests`, `AddRecurringSubscriptionCurrencyMigrationTests`, `RecurringDetectionRulesTests`, `RecurringPatternDetectorTests`, `RecurringPriceChangesTests`, `SimilarMerchantsTests`, `SubscriptionPriceChangeTests`, `SubscriptionPriceAlertTests`.

## Detailed rules

The money-flow services read the owner's cash through `ICashTransactionReader` instead of accounts: `GetLabeledEntries` (entries with their label ids, optionally filtered to outflows or one label, with an explicit `endInclusive` so no tick arithmetic is needed on PostgreSQL) and `GetRecurringCandidates` (non-zero entries with description, contractor, currency code and entry id). Savings rate, expense distribution and essential spending resolve classifications from the shared label catalog; the investment rate and the paycheck estimator's salary average select entries by the `Salary` label only (the investment rate takes its investment side from trades). Entries carry label ids only. Recurring-payment detection reads its candidates (non-zero entries from about 37 months before the as-of date) once per call, and the cash-flow forecast seeds its balance by walking the whole pooled cash ledger with `OwnerLedgerWalk`; neither is limited to a former account. `RecurringTransactionEntryReference` carries only the entry id; the browser client does not load these entries. `UserPlanVerifier` limits only the entry count (cash, bond and trades, each counted by the owner key in grouped SQL); plan levels no longer cap accounts, and the account endpoints have no cap. The administration total tracked money values each user's pooled cash and bond positions plus their pooled investments; the accounts-count metric is gone.
