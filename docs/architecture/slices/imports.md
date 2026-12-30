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
    DET -->|"no exact or potential match"| NEW["Eligible rows → owner ledger"]
    DET -->|"exact overlap or possible match"| REV["Review unpaired rows on exact overlap<br/>or possible zero-price matches alone"]
    REV -->|"cash/bonds: user picks imported side"| ADD["Make the group match the file:<br/>keep matching rows, delete the rest,<br/>insert the surplus (one atomic operation)"]
    NEW & ADD --> INV["Invalidate owner caches ·<br/>evaluate alerts · notify page"]
```

## The three pipelines side by side

| | Cash | Bonds | Investments |
| --- | --- | --- | --- |
| Partition | one currency per import | many bond definitions per request, reviewed per definition | listing per row (instrument search) |
| Execution | background job on one worker, bounded channel (256, waits when full) | inside the request | background job on one worker, one shared queue |
| Concurrency | jobs run one at a time; conflict decisions run on the HTTP request, not the worker | per request | one queued or running job (import or resolve) per owner |
| Progress | SignalR `/hubs/currency-import` sends new conflicts and counters during processing, with a full status at start and finish (including failure). Status polling provides full snapshots for recovery. | response body | status poll only |
| Conflict review | `import/jobs/{id}/resolve` (one side per day; imported makes the day match the file) | `import/resolve` (every file row of each accepted day and definition; makes them match) | `jobs/{id}/resolve` (selected row numbers) |
| Result lifetime | finished jobs kept 5 h, then removed | none | 1 h in memory |
| Extra limits | plan entry limit on the whole file before detection (duplicates count), then on the net increase of the replaced days | plan entry limit on the whole file before detection, then on the net increase of the replaced days | plan entry limit on the file, then on the accepted batch; at most 50 distinct searched instruments |

## How it works

### Conflict detection

```mermaid
flowchart TB
    IN["Imported rows"] --> G["Split into groups<br/>cash: UTC day · bonds: (day, definition)<br/>investments: (trade date, listing)"]
    G --> W["Existing owner rows of the same group"]
    W --> KEY["Match key: posting time (second precision) + signed value<br/>(investments: listing · date · side · qty · price · currency · fee)"]
    KEY --> EX{"Any incoming occurrence<br/>pairs with an existing one?"}
    EX -->|no| ZERO{"Zero-price trade with a<br/>possible saved match?"}
    ZERO -->|yes, one per saved occurrence| SUR
    ZERO -->|no| NEW["Remaining rows eligible for saving<br/>(batched inserts; for cash and investments<br/>only the refused rows of a batch fail)"]
    EX -->|yes| HOLD["Insert nothing from this group"]
    HOLD --> PAIR["Paired occurrences: already present<br/>(cash job never publishes them; bond result lists them<br/>as 'Exact match' and the wizard can hide them;<br/>investments only count them)"]
    HOLD --> SUR["Every unpaired incoming occurrence → review<br/>(key absent or surplus, with existing count)"]
    HOLD --> MIS["Cash/bonds: every unpaired existing row → review<br/>(no imported side; shown as 'will be removed')"]
    SUR & MIS --> DEC{"Decision per cash day, bond definition and day, or trade row"}
    DEC -->|imported side| ADD["Cash/bonds: keep paired rows, delete unpaired existing rows<br/>and insert unpaired file rows atomically<br/>investments: add the reviewed row"]
    DEC -->|existing side| SKIP["Skip — the group stays as it is"]
```

Existing rows in a group that do not match never block an import. But one exact overlap holds back the whole group: its other incoming rows wait for review instead of being inserted, and for cash and bonds the group's existing rows missing from the file are offered too, because keeping the imported side removes them. The import wizard puts file differences beside saved entries, grouped by date. The user can choose per cash day, per bond and day, or per investment row, and can apply either choice to all. Cash and bond entries that would be removed are crossed out before saving. Each day also counts the rows that are in both and stay: bonds from their paired entries, cash from the file rows of that day that are not listed as a difference. A listed file row with the same time and amount as a saved entry says so, because adding it doubles that entry. Investment review distinguishes possible zero-price matches from identical priced trades and submits the selected review row numbers. The review counts rows saved by the initial import separately. Started reviews can be reopened while navigating within the same signed-in app.

The cash and bond preview shows the differences when the import ran. Every reviewed group has a [fingerprint](../../../code/FinanceManager.Application/Transactions/Import/SavedEntriesFingerprint.cs) of its saved entries (id, posting time, value, description and, for cash, contractor; not the labels, which the review does not show and the label worker sets later). Saving the file's side compares it with the live ledger:

- **Unchanged:** the group is saved.
- **The file already matches the group:** nothing is written and nothing is checked, so sending the same choices twice is harmless.
- **Changed, or no fingerprint sent:** the whole request is refused with `409` and nothing is saved. The answer (bonds) or the import job (cash) holds the fresh comparison of the changed groups. The wizard says which days changed, asks again for those and keeps the other choices.

The bond wizard sends the fingerprints back with its choices. A cash job already keeps the review on the server, so it keeps the fingerprint too; a refreshed day gets new conflict ids, and a decision on the old ids is `404`. Decisions on one job are applied one request at a time, so a second tab never reports a day as saved while the first save can still be refused. Keeping the saved side writes nothing and is not checked.

The check and the writes run in one serializable transaction (`IAtomicOperation.ExecuteSerializableAsync`). PostgreSQL refuses to delete a row that another request changed or deleted since the check, and refuses one of two overlapping saves; the operation then runs again and sees the change. SQL Server locks the checked rows and the range between them until the commit, so another request waits. When both want the same row, SQL Server ends one of them as a deadlock victim: the save then runs again and sees the change, or the other request fails and its user is told. The plan limit is counted in the same transaction, so other writes of the same user can wait for the save as well. An entry added by another request between the check and the commit is not among the rows that were read, so it is never deleted and stays as if it had been added right after the save. The in-memory guest sandbox has no transactions.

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
    opt days kept as imported
        W->>C: POST bonds/import/resolve (every file row of each accepted day and definition, and the fingerprints)
        C->>S: ReplaceOwnerDays with the reviewed fingerprints
        S->>S: refuse the whole request when saved entries changed since the review
        S->>S: check plan limit for the net increase
        S->>S: one atomic operation per request: in each (day, definition) delete the owner's rows missing from the file, insert the file's unmatched rows
        S->>S: invalidate the owner's cache after the commit
        S-->>C: result
        C-->>W: result — a retry gives the same rows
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
        J->>S: pair exact rows, flag possible zero-price matches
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
| I1 | An exact overlap holds back its group (cash day, bond definition + day, listing + trade date) and offers every unpaired incoming occurrence. Without exact overlap, only possible zero-price duplicates require review | `CashImportService` and `BondImportService` over `ImportConflictDetector`, `InvestmentTradeImportService` |
| I2 | Choosing the existing side changes nothing. Cash and bonds: choosing the imported side makes the group (UTC day of the currency, or day and definition) match the file — saved rows that pair with a file row stay untouched with their labels and descriptions, owner-scoped deletes of the unpaired saved rows and inserts of the unpaired file rows run in one `IAtomicOperation`; investments add the reviewed rows and never delete | all three resolve paths, `ITransactionEntryRepository.DeleteByOwner` (ids) |
| I3 | Cash: decisions apply per day; a pick of neither or both sides, or both sides for one day, is `400`, an unknown job or conflict `404`, a failed save reopens every day the request resolved (on either side), puts the job back to waiting for decisions and answers `500`, a plan-limit breach on the net increase `400`, saved entries changed since the review `409` with the fresh comparison in the job | `CashTransactionsController` resolve, `CashImportJobStore`, `CashImportService.ReplaceOwnerDays` |
| I4 | Bonds: resolve makes every submitted (day, definition) match the file and checks the plan limit for the net increase, so a retry is idempotent; saved entries changed since the review, or a missing fingerprint, are `409` with the fresh comparison and save nothing; a group with a non-UTC row is left untouched; the owner's cache is invalidated after the commit | `BondImportService.ReplaceOwnerDays` |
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
| A cash or bond day kept as imported fails partway through its update | Deletes and inserts roll back together on relational providers (the in-memory provider has no transaction); cash days are reopened for retry and bond rows are reported as failed |
| Unknown instrument in a trade row | Confirmed external instruments are added to the catalog even when incomplete; unmatched rows and external ones missing a name or ticker fail (`instrument_not_found`); a blocked security type fails with `instrument_import_failed` ([assets](assets-pricing.md#provider-symbol-resolution-during-instrument-import)) |
| Several listings match a trade row | Row fails before duplicate review (`instrument_ambiguous`); supplying the exchange MIC or `listing:<id>` disambiguates |
| `listing:<id>` row | Needs an active listing (`listing_not_found`) whose currency and venue match the row (`listing_mismatch`) |
| The database refuses a cash or trade row | Rows are saved up to 500 at a time. A refused batch is saved again in halves until only the refused rows are left out; they are reported as failed and the others stay saved |
| A batch fails for another reason | After a timeout, deadlock or lost connection during the inserts it is tried once more in two halves. What fails again is reported as failed, for cash with the date, amount and reason of each row |
| A save fails so that it is unclear whether its rows are stored (for example, the answer to the commit is lost) | It is not tried again. The rows count as failed, and one message at the end says that they may have been saved and that the file can be imported again: stored rows match exactly or go to review after price recovery. The owner's cache is invalidated and alerts are evaluated as after a successful save |
| The currency lookup of a trade fails | Only the trades that need that lookup fail |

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
- Price recovery and replay through the worker and history endpoint: [OwnerInvestmentImportControllerTests](../../../code/FinanceManager.Tests.Integration/Features/Transactions/Investments/Controllers/OwnerInvestmentImportControllerTests.cs).
- Jobs: `CashImportJobStoreTests`, `CashImportBackgroundServiceTests`, `CashImportHubTests`, `InvestmentImportJobsTests`, `CashImportJobOwnershipTests`, `OwnerInvestmentImportControllerTests`.
- Persistence batches and day replacement: `SqliteCurrencyImportBatchTests`, `SqliteBondImportBatchTests` (atomic rollback), `SqliteOwnerEntryRepositoryTests` (owner-scoped delete by ids), `CsvImportBatchTests` (cash and trade batches with refused rows and cancellation on every provider), `ConcurrentImportSaveTests` (a change between the check and the save on PostgreSQL and SQL Server).
- UI: `TransactionsImportPageTests`, `CurrencyImportJobTrackerTests`, `*ConflictResolverTests`, `*ImportMapperTests`.

## Detailed rules

Owner imports compare against every row the owner has in the selected currency or bond definition for the first through the last imported UTC day. Only exact matches (second precision, signed value, multiplicity) trigger a review; once a day group has one, every unpaired incoming row of that group is offered for review instead of being inserted, together with the owner's rows of the group that the file does not carry. Unrelated existing rows on a day without an exact match never block an import and are left alone. Keeping the imported side makes the group match the file in one atomic operation that also reads and compares the saved rows: saved rows that pair with a file row stay untouched (their labels and descriptions survive), the other saved rows are deleted and the file's unpaired rows inserted, so the group's balance change then matches the file; transaction rules are applied to the inserted cash rows only. Among rows with the same key, those with the same description (and, for cash, contractor) pair first and the rest pair by position. After a failed cash decision the wizard reloads the job status and shows the reopened days again. Bond import takes rows for several definitions in one request and reviews each definition on its own; `POST .../bonds/import/resolve` takes every file row of each accepted day and definition and makes them match, so a retry gives the same result. Cash imports collect the rows of many days into one save and report progress after each save. Owner CSV exports carry the signed change and name the currency code or bond definition in the file name. `GetPostingDateRangeByOwner` returns the posting dates of the owner's oldest and newest entry of one currency or bond definition; `GET .../export/range` serves it as the shared `TransactionEntryDateRangeDto` (`204` when the owner has no entry there) so the export dialog can bound its dates and offer Export all.

[OwnerInvestmentImportController](../../../code/FinanceManager.Api/Features/Transactions/Investments/Controllers/OwnerInvestmentImportController.cs) starts and resolves owner-scoped CSV import jobs. Both phases use one bounded worker queue with at most one queued or running job per owner, restore the guest sandbox when applicable, and keep results in memory for one hour. [InvestmentTradeImportService](../../../code/FinanceManager.Application/Transactions/Investments/InvestmentTradeImportService.cs) uses the Add trade instrument search and write service, saves the trades of known listings together (`AddOwnerBatchAsync`) and the first trade of a new instrument on its own, and compares occurrences by listing, date, side, quantity, unit price, currency and fee. The worker checks the full file against the entry limit and allows at most 50 distinct searched instrument identifiers before any instrument lookup; exact `listing:<id>` rows need no search and do not count. An exact match on a listing and day sends additional rows in that group to review.

A stored price has no marker distinguishing recovery from manual entry. After exact pairing, each remaining saved trade can flag one incoming zero-price row with the same listing, date, side, quantity, currency and fee. The wizard defaults to keeping the saved trade. Selecting the file row adds a separate trade and never updates the original. With two priced trades and three otherwise identical zero-price rows, two go to review and one is added if there is no exact overlap.

The review remembers the IDs of the trades that are saved when it starts, including additions from the same file. On approval, only matching trades with another ID can stand for selected rows: exact priced ones satisfy selected priced rows first, and the rest satisfy selected zero-price rows. Changing the price of a saved trade or deleting one does not affect the selected rows.
