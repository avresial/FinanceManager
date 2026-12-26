# Finding subscriptions in a long history — #1332

Measured 2026-12-23 on an Apple M1 Max (10 cores, 64 GB), macOS 26.7.3, .NET 11.0.0 Release. Baseline: commit `882160210`.

## Result

The Subscriptions page, the cash flow forecast and subscription price alerts wait while payments are grouped into subscriptions. Times cover that analysis only, for the expenses of one currency, in memory and without the database.

| History | Transactions | Names | Runs | Before, median (min–max) | After, median (min–max) | Memory before → after | Speed-up |
|---|---:|---:|---:|---:|---:|---:|---:|
| Typical | 100 | 34 | 101 | 4.0 ms (3.8–4.2) | 0.6 ms (0.5–0.7) | 4.1 → 0.6 MB | 7x |
| Typical | 1,000 | 77 | 7 | 324.5 ms (321.3–419.0) | 6.6 ms (6.3–7.2) | 327.8 → 8.2 MB | 49x |
| Typical | 1,700 | 77 | 5 | 1,215.3 ms (1,204.3–1,246.3) | 9.9 ms (9.9–10.1) | 1,305.0 → 15.2 MB | 123x |
| Typical | 3,900 | 77 | 5 | 6,334.0 ms (6,276.4–6,505.2) | 32.7 ms (32.6–33.0) | 6,989.0 → 56.8 MB | 194x |
| Random shopping | 100 | 39 | 101 | 13.6 ms (13.5–13.9) | 0.4 ms (0.4–0.4) | 13.2 → 0.3 MB | 32x |
| Random shopping | 1,000 | 40 | 7 | 854.4 ms (853.3–865.0) | 3.1 ms (3.1–3.3) | 1,005.5 → 7.1 MB | 275x |
| Random shopping | 1,700 | 40 | 5 | 1,954.8 ms (1,944.6–2,050.3) | 6.3 ms (6.3–7.0) | 2,353.3 → 14.7 MB | 310x |
| Random shopping | 3,900 | 40 | 5 | 6,650.6 ms (6,616.6–6,707.8) | 18.8 ms (18.7–18.9) | 8,161.2 → 47.2 MB | 353x |
| Unique names | 100 | 100 | 101 | 24.3 ms (24.2–25.8) | 4.3 ms (4.3–4.6) | 23.8 → 0.4 MB | 6x |
| Unique names | 1,000 | 1,000 | 5 | 1,703.5 ms (1,696.8–1,749.6) | 317.3 ms (316.2–317.7) | 1,843.9 → 9.9 MB | 5x |
| Unique names | 3,900 | 3,900 | 3 | 13,801.6 ms (13,621.2–13,911.1) | 4,506.5 ms (4,495.4–4,518.3) | 14,977.8 → 79.6 MB | 3x |

- **Typical:** up to 10 monthly subscriptions, 4 bills and 3 yearly fees, and otherwise purchases at 60 shops over 37 months.
- **Random shopping:** 40 shops and random amounts within 25 months, so most purchases start a group of their own. This is the worst case described in the issue.
- **Unique names:** the same, with a different reference number in every name.

## Why it was slow, and what changed

Comparing merchant names took about 99% of the time; calculating medians took about 1%. Names were compared for every payment with every existing group, and once more for every group with every other group when looking for price changes. Each comparison cleaned both names again and allocated a full distance table.

Now each name is cleaned once and each pair of different names is compared once per analysis. Grouping and the search for price changes then look only at groups of a similar merchant, in the same order as before. A name comparison also stops as soon as the names are too different. Nothing is kept after the analysis.

## Limits

The remaining cost grows with the square of the number of **different names**, not of payments. A bank that writes a new reference number into every name still makes 3,900 payments take 4.5 seconds, a third of the time before.

## Look-alike names — #1449

Measured 2026-12-26 on the same machine, detection only, synthetic data. Baseline: `develop` at `4bb5d110f`.

About 400 merchants whose names differ only in a number (`Merchant 123`, `Merchant 456`), so most count as the same merchant. Median of 3 runs, identical results.

| Payments | Before | After | Memory before → after |
|---:|---:|---:|---:|
| 4,000 | 8.5 s | 2.9 s | 17 → 3.5 GB |
| 8,000 | 35.8 s | 8.5 s | 68 → 12 GB |

Fitting a payment into a group copied and sorted all amounts of that group. Each group now keeps its amounts sorted and needs only the median, the smallest and the largest. The analysis also stops when the request is cancelled.

The rest of the time comes from `RecurringYearlyHistory`, which repeats the analysis for every merchant with a yearly-looking charge, about 400 times at 8,000 payments. It was left as it is: similarity is not transitive (A can match B and B match C while A does not match C), so analysing those merchants together can give other results, and almost none of them share the same set of payments.

The harness has the same data as **Look-alike names**, compared with the code from before #1332: 300 payments 12 ms → 7.5 ms, 1,000 payments 912 ms → 168 ms.

## Repeat it

From `code/FinanceManager.Benchmarks`; no database or Docker is needed:

```bash
dotnet run -c Release -- --recurring-detection           # the table, about 3 minutes
dotnet run -c Release -- --recurring-detection --check   # identical results, about 1 minute
```

"Before" is an unchanged copy of the four replaced files in `RecurringDetection/Baseline`. The sides alternate, and all data is generated from fixed random seeds.

`--check` compares every field of every result, in order, as expenses and as income, per currency and for all currencies together. It covers 2,500 small generated histories (similar names, moved dates, price changes and returns to an old price, yearly series that need older history, three currencies, same-day payments, entries in random order), the histories of the table at 1,000 payments (look-alike names at 300), an empty one and the demo data.

The copy is only valid while the detection rules stay the same. A change to them should delete `RecurringDetection` with its command. `SimilarMerchantsTests` stays: it compares the faster name comparison with a plain distance table.
