# 9. Architecture decisions

[Architecture index](README.md)

The records below reconstruct decisions from the implementation and existing repository guidance on **2026-10-05**. Their status is **reconstructed / implemented**: the design exists, but these records are not original approvals or proof of historical motivation. Each record distinguishes observed behavior from the present-day assessment of consequences and alternatives. Dates identify documentation, not the date the design was first chosen.

```mermaid
flowchart TB
    A1["0001<br/>Layered modular monolith"]:::base
    A7["0007<br/>Shared API contracts"]:::acc
    A2["0002<br/>Provider fallback composition"]:::acc
    A3["0003<br/>Snapshots ≠ data caches"]:::acc
    A4["0004<br/>Separate MCP authorization"]:::acc
    A5["0005<br/>Normalized portfolio movements"]:::acc
    A6["0006<br/>Account models w/o inheritance"]:::sup
    A8["0008<br/>Owner-keyed transaction ledger"]:::acc
    A1 -->|context for| A7
    A1 --> A2
    A1 --> A3
    A1 --> A4
    A1 --> A5
    A1 --> A8
    A6 -->|superseded by| A8
    classDef base fill:#1f6f8b,color:#fff
    classDef acc fill:#2e7d32,color:#fff
    classDef sup fill:#9e9e9e,color:#000,stroke-dasharray: 4 3
```

🟦 foundation · 🟩 implemented · ⬜ superseded

| Record | Decision represented by current code | Primary consequences |
| --- | --- | --- |
| [0001 — Layered modular monolith](decisions/0001-layered-modular-monolith.md) | A single API host serves WASM and feature slices behind inward dependency boundaries | Simple deployment/composition and shared database; coupled release and scaling |
| [0002 — Compose external provider fallback](decisions/0002-compose-external-provider-fallback.md) | Provider adapters, configured ordering and explicit outcome/cancellation semantics | Availability options without feature-specific provider wiring; quota, latency and provenance remain concerns |
| [0003 — Separate rendered snapshots and data caches](decisions/0003-separate-ui-snapshots-and-data-caches.md) | Paint last rendered UI state and always refresh; use TTL caching separately | Immediate continuity without skipping freshness; invalidation/context/race discipline is required |
| [0004 — Separate MCP authorization from the SPA session](decisions/0004-separate-mcp-authorization.md) | OAuth scope/resource/reference-token grants secure MCP; tools derive owner identity from the principal | Independent AI-client revocation and identity isolation; extra certificate/grant lifecycle |
| [0005 — Normalize portfolio movements without return semantics](decisions/0005-normalize-portfolio-movements.md) | A shared movement ledger feeds money-weighted return and attribution, with calculations kept in consumer services | Common normalization with explicit signs/FX in consumers; TWR still has a separate path |
| [0006 — Account models without implementation inheritance](decisions/0006-account-models-without-inheritance.md) | Historical account model | Superseded by [ADR 0008](decisions/0008-owner-keyed-transaction-ledger.md) |
| [0007 — Shared API contracts](decisions/0007-shared-api-contracts.md) | Independent transport models shared by API, Application and browser | Domain/persistence remain separate; explicit mapping and incremental migration |
| [0008 — Owner-keyed transaction ledger](decisions/0008-owner-keyed-transaction-ledger.md) | Pool balances by owner and instrument from signed changes | Accepted, implemented (#1144) |

## Recording future decisions

Add a numbered ADR when a change materially affects boundaries, persistence/consistency, financial meaning, external contracts, deployment, or a recurring crosscutting pattern. A prospective record should state status, context, the chosen option, supporting evidence, consequences, viable alternatives and when they would become preferable. Link the issue/PR that establishes approval; do not infer approval from the existence of an implementation.

Keep superseded records and link their replacement. Routine coding choices belong in the [conventions](concepts/coding-conventions.md), and a procedure belongs in a runbook. Open decisions such as the supported database baseline belong in [section 11](11-risks-and-technical-debt.md) until resolved. The [maintenance guide](maintenance.md) specifies documentation updates accompanying architectural changes.
