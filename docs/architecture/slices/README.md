# Slice articles

[Architecture index](../README.md) · [5. Building blocks](../05-building-block-view.md#core-slices)

Deep dives into the core financial logic. Chapter 5 shows where each slice sits; these articles explain how it works and what must stay true. Each one follows the same template:

```mermaid
flowchart LR
    A["Answers<br/>one question"] --> B["In one picture<br/>model + boundaries"] --> C["How it works<br/>main flows"] --> D["Rules that must hold<br/>numbered invariants"] --> E["Edge cases"] --> F["Code map<br/>per layer"] --> G["Tests that prove it"] --> H["Detailed rules<br/>the full reference text"]
```

| Slice | Answers |
| --- | --- |
| [Owner ledger](owner-ledger.md) | What has the owner recorded, and what is each position at an instant? |
| [Assets and pricing](assets-pricing.md) | What is this instrument, and what is one unit worth on a day in my currency? |
| [Portfolio valuation and returns](portfolio-valuation.md) | What are the holdings worth, what did they cost, and how did they perform? |
| [Imports](imports.md) | How do CSV rows become ledger entries without duplicates? |
| [Money flow and net worth](money-flow.md) | Where does the money go, how much is saved, what is the owner worth? |

## Writing rules

- **One home per fact.** Slice detail lives here; chapters keep an overview and link in. Crosscutting rules (chapter 8) and runtime sequences (chapter 6) stay in their chapters and are linked, not copied.
- **Only core slices.** Add an article when a slice has real invariants that a change could break. Administration, alerts and similar features stay in chapter 5.
- **Invariants are checkable.** Each rule names where it is enforced; each article lists the tests that prove its rules.
