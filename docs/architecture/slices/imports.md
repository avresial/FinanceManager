# Imports

[Architecture index](../README.md) · [Slices](README.md) · [6.3 Cash import runtime](../06-runtime-view.md#63-asynchronous-currency-import-and-conflict-resolution) · [Owner ledger](owner-ledger.md)

**Answers:** how do rows from a bank or broker CSV become owner ledger entries without duplicating what is already there?

## In one picture

```mermaid
flowchart LR
    CSV["CSV file<br/>(browser)"] --> MAP["Wizard: header mapping<br/>shared CsvHeaderMappings<br/>(investment fields prefixed Investment.)"]
    MAP --> K{"Kind"}
    K -->|cash| CA["POST api/transactions/cash/import?currencyId=<br/>async job + SignalR"]
    K -->|bond| BO["POST api/transactions/bonds/import<br/>synchronous"]
    K -->|investment| IN["POST api/transactions/investment/import<br/>async job + polling"]
    CA & BO & IN --> DET["Conflict detection per group<br/>(cash day · bond definition + day · listing + trade date)"]
    DET -->|"no exact overlap in group"| NEW["Whole group → owner ledger"]
    DET -->|"any exact overlap"| REV["Group held back:<br/>unmatched incoming rows → review"]
    REV -->|"user picks imported side"| ADD["Add only the reviewed rows"]
    NEW & ADD --> INV["Invalidate owner caches ·<br/>evaluate alerts · notify page"]
```

## The three pipelines side by side

| | Cash | Bonds | Investments |
| --- | --- | --- | --- |
| Partition | one currency per import | many bond definitions per request, reviewed per definition | listing per row (instrument search) |
| Execution | background job on one worker, bounded channel (256, waits when full) | inside the request | background job on one worker, one shared queue |
| Concurrency | jobs run one at a time; conflict decisions run on the HTTP request, not the worker | per request | one queued or running job (import or resolve) per owner |
| Progress | SignalR `/hubs/currency-import` + status poll | response body | status poll only |
| Conflict review | `import/jobs/{id}/resolve` | `import/resolve` (re-submits original rows per key) | `jobs/{id}/resolve` (selected row numbers) |
| Result lifetime | finished jobs kept 5 h, then removed | none | 1 h in memory |
| Extra limits | plan entry limit on the whole file before detection (duplicates count), then per approved addition | plan entry limit on the whole file before detection, then on the still-missing batch | plan entry limit on the file, then on the accepted batch; at most 50 distinct searched instruments |

## How it works

### Conflict detection

```mermaid
flowchart TB
    IN["Imported rows"] --> G["Split into groups<br/>cash: UTC day · bonds: (day, definition)<br/>investments: (trade date, listing)"]
    G --> W["Existing owner rows of the same group"]
    W --> KEY["Match key: posting time (second precision) + signed value<br/>(investments: listing · date · side · qty · price · currency · fee)"]
    KEY --> EX{"Any incoming occurrence<br/>pairs with an existing one?"}
    EX -->|"no (or investment row without listing)"| NEW["Whole group eligible for saving<br/>(cash/bonds: batched inserts;<br/>investments: row by row, failures reported per row)"]
    EX -->|yes| HOLD["Insert nothing from this group"]
    HOLD --> PAIR["Paired occurrences: already present<br/>(cash job never publishes them; bond result lists them<br/>as 'Exact match' and the wizard can hide them;<br/>investments only count them)"]
    HOLD --> SUR["Every unpaired incoming occurrence → review<br/>(key absent or surplus, with existing count)"]
    SUR --> DEC{"User decision"}
    DEC -->|imported side| ADD["Add the reviewed row"]
    DEC -->|existing side| SKIP["Skip — never deletes an existing row"]
```

Existing rows in a group that do not match never block an import and are never offered for replacement. But one exact overlap holds back the whole group: its other incoming rows wait for review instead of being inserted. The cash and bond wizards present review decisions grouped by day (for bonds, across definitions); investment review accepts individual CSV row numbers.

### Cash import

Full sequence and job states: [§6.3](../06-runtime-view.md#63-asynchronous-currency-import-and-conflict-resolution).

### Bond import

```mermaid
sequenceDiagram
    participant W as Bond import wizard
    participant C as BondTransactionsController
    participant S as BondImportService
    W->>C: POST bonds/import (rows for any mix of definitions)
    C->>S: import per definition
    S-->>C: imported counts + conflicts per definition
    C-->>W: result (synchronous)
    opt conflicts accepted
        W->>C: POST bonds/import/resolve (original rows of each accepted key)
        C->>S: re-read existing, keep only still-missing occurrences
        S->>S: check plan limit once for that batch
        S-->>C: result
        C-->>W: result — a retry after a partial commit cannot duplicate
    end
```

### Investment import

```mermaid
sequenceDiagram
    participant UI as Investment import wizard
    participant C as OwnerInvestmentImportController
    participant J as InvestmentImportJobs (one reader)
    participant S as InvestmentTradeImportService
    UI->>C: POST api/transactions/investment/import (mapped rows)
    C->>J: Start(owner, rows)
    alt owner already has a queued/running job
        J-->>C: OwnerBusy
        C-->>UI: rejected
    else shared queue full
        J-->>C: QueueFull (owner slot released)
        C-->>UI: rejected
    else job admitted
        J-->>C: job id (queued)
        J->>S: import rows, find exact matches
        S-->>J: imported + rows for review
        loop until finished
            UI->>C: GET status (owner-scoped)
            C-->>UI: progress / review rows
        end
        opt rows await review
            UI->>C: resolve(selected review row numbers)
            C->>J: Resolve — same queue, same per-owner slot
            J->>S: re-read existing counts, skip occurrences added since review
            S->>S: check plan limit for the batch, add, clear the review list
        end
    end
    Note over J: result kept in memory for 1 hour, then expires
```

Unlike the cash import (§6.3), investment import has no SignalR hub; the browser polls status.

## Rules that must hold

| # | Rule | Enforced in |
| --- | --- | --- |
| I1 | Only an exact overlap triggers review; it holds back its group (cash day, bond definition + day, listing + trade date) and offers every unpaired incoming occurrence | `CashImportService`, `BondImportService`, `InvestmentTradeImportService` over `ImportConflictDetector` |
| I2 | Choosing the existing side skips the row; no import path deletes an existing entry | all three resolve paths |
| I3 | Cash: each approved addition rechecks the plan limit; a pick of neither or both sides is `400`, an unknown job or conflict `404`, a failed save reopens the conflict and answers `500`, a plan-limit breach `400` | `CashTransactionsController` resolve, `CashImportService.ApplyOwnerConflict` |
| I4 | Bonds: resolve re-reads the definition, adds only still-missing occurrences and checks the plan limit once for that batch, so a retry is idempotent | `BondImportService` |
| I5 | Investments: resolve re-reads existing counts, skips occurrences added since review, checks the plan limit for the batch and returns no further conflicts | `InvestmentTradeImportService.ResolveAsync` |
| I6 | Job status and decisions are visible only to the job's owner: cash and investment HTTP calls answer `404` for another user's job, and the cash hub's `JoinJob` throws `HubException` | job stores, `CashImportHub`, controllers |
| I7 | An owner has at most one queued or running investment job; the shared queue answers `QueueFull` and releases the slot | `InvestmentImportJobs` |
| I8 | Instrument search happens before any database write; provider HTTP never runs inside the write ([assets](assets-pricing.md)) | `InstrumentImportService` |
| I9 | Queues and job state live in process memory; a restart loses queued work and status, not committed rows | job stores |

## Edge cases

| Situation | Behaviour |
| --- | --- |
| Investment CSV with more than 50 distinct searched instruments | Rejected before any lookup; exact `listing:<id>` rows do not count |
| Shared cash queue full | Request waits for capacity before `202` |
| Shared investment queue full | `QueueFull`; owner slot released |
| Host restarts mid-import | Committed batches stay; job status and queued jobs are gone |
| Unknown instrument in a trade row | Confirmed external instruments are added to the catalog even when incomplete; unmatched rows and external ones missing a name or ticker fail (`instrument_not_found`); a blocked security type fails with `instrument_import_failed` ([assets](assets-pricing.md#provider-symbol-resolution-during-instrument-import)) |
| Several listings match a trade row | Row fails before duplicate review (`instrument_ambiguous`); supplying the exchange MIC or `listing:<id>` disambiguates |
| `listing:<id>` row | Needs an active listing (`listing_not_found`) whose currency and venue match the row (`listing_mismatch`) |
| One trade row fails to save | Investment rows are saved one by one: the failure is reported per row and the other rows stay saved |

## Code map

| Layer | Where |
| --- | --- |
| Components | `Features/Transactions/Import` (wizard, CSV reader), `Features/Transactions/{Cash,Bonds,Investments}` import components, `CurrencyImportJobTracker` |
| Api | `CashTransactionsController` + `Cash/Services` (job store, channel, worker) + `Cash/Hubs`; `BondTransactionsController`; `OwnerInvestmentImportController` + `Investments/Services/InvestmentImportJobs.cs`; `Import/Controllers/CsvHeaderMappingController.cs` |
| Application | `Transactions/Import` (cash, bond, conflict detector, entry-limit validator, header mappings), `Transactions/Investments/InvestmentTradeImportService.cs`, `Assets/Discovery/InstrumentImportService.cs` |
| Domain | `Transactions/Import` (job state, conflict, result), `Transactions/{Cash,Bonds}/Imports` |
| Infrastructure | entry repositories (batched writes), `Features/Transactions/Import/Repositories` |

## Tests that prove it

- Detection and services: `ImportConflictDetectorTests`, `CashImportServiceTests`, `BondImportServiceTests`, `InvestmentTradeImportServiceTests`.
- Jobs: `CashImportJobStoreTests`, `CashImportBackgroundServiceTests`, `CashImportHubTests`, `InvestmentImportJobsTests`, `CashImportJobOwnershipTests`, `OwnerInvestmentImportControllerTests`.
- Persistence batches: `SqliteCurrencyImportBatchTests`, `SqliteBondImportBatchTests`.
- UI: `TransactionsImportPageTests`, `CurrencyImportJobTrackerTests`, `*ConflictResolverTests`, `*ImportMapperTests`.

## Detailed rules

Owner imports compare against every row the owner has in the selected currency or bond definition for the first through the last imported UTC day. Only exact matches (second precision, signed value, multiplicity) trigger a review; once a day group has one, every unpaired incoming row of that group is offered for review instead of being inserted. Unrelated existing rows on the same day never block an import and are never offered for replacement. Bond import takes rows for several definitions in one request and reviews each definition on its own; `POST .../bonds/import/resolve` takes the original rows of each accepted key and adds only the still-missing occurrences, so a retry after a partial commit cannot duplicate. Owner CSV exports carry the signed change and name the currency code or bond definition in the file name. `GetPostingDateRangeByOwner` returns the posting dates of the owner's oldest and newest entry of one currency or bond definition; `GET .../export/range` serves it as the shared `TransactionEntryDateRangeDto` (`204` when the owner has no entry there) so the export dialog can bound its dates and offer Export all.

[OwnerInvestmentImportController](../../../code/FinanceManager.Api/Features/Transactions/Investments/Controllers/OwnerInvestmentImportController.cs) starts and resolves owner-scoped CSV import jobs. Both phases use one bounded worker queue with at most one queued or running job per owner, restore the guest sandbox when applicable, and keep results in memory for one hour. [InvestmentTradeImportService](../../../code/FinanceManager.Application/Transactions/Investments/InvestmentTradeImportService.cs) uses the Add trade instrument search and write service, and compares occurrences by listing, date, side, quantity, unit price, currency and fee. The worker checks the full file against the entry limit and allows at most 50 distinct searched instrument identifiers before any instrument lookup; exact `listing:<id>` rows need no search and do not count. An exact match on a listing and day sends additional rows in that group to review.
