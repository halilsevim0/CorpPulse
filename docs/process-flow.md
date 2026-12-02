# Process Flows — CorpPulse

Three views of the same system, each for a different reader:

1. **Order-to-cash with risk checkpoints.** The business process, showing where each of CorpPulse's three risks arises. For business stakeholders.
2. **Invoice status lifecycle.** The states an invoice moves through, and which one feeds the overdue pool. For finance and data owners.
3. **Dashboard request flow.** What happens technically when the dashboard loads. For developers.

Requirement IDs (FR-, BR-) refer to the [FRD](FRD.md).

---

## 1. Order-to-cash with risk checkpoints

Each red node is a point where value leaks. CorpPulse watches these three points.

```mermaid
flowchart TD
    subgraph Sales["Sales"]
        A([Customer request]) --> B[Prepare quote]
        B --> C{Discount<br/>requested?}
        C -- Yes --> D[Apply discount]
        C -- No --> E[List price]
        D --> F[Confirm order]
        E --> F
    end

    subgraph Finance["Finance / ERP"]
        F --> G[Issue invoice<br/>DueDate = +30 days SME, +60 days Enterprise]
        G --> H{Paid by<br/>due date?}
        H -- Yes --> I([Status = Paid])
        H -- No --> J[Status = Overdue]
        J --> K[Collection follow-up]
        K --> I
    end

    subgraph Account["Account management"]
        I --> L{New order within<br/>60 days?}
        L -- Yes --> A
        L -- No --> M[Customer goes quiet]
    end

    D -.->|"discount > margin"| R1["RISK 1 · Margin erosion<br/>FR-01 · BR-05..07"]
    J -.->|"cash not collected"| R2["RISK 2 · Collection risk<br/>FR-02 · BR-08..10"]
    M -.->|"60-90 days: warning<br/>more than 90: high risk"| R3["RISK 3 · Churn<br/>FR-03 · BR-11..13"]

    classDef risk fill:#fde8e8,stroke:#d03b3b,color:#0b0b0b
    class R1,R2,R3 risk
```

**Reading the flow**
- **Margin erosion starts at the quote.** A discount larger than the product's margin turns a sale into a loss. POS Terminal Hardware has a 15% list margin, so a typical Enterprise discount of about 22% sells it at a loss.
- **Collection risk starts after invoicing.** Revenue is booked when the invoice is issued (accrual basis), but cash only arrives at `Paid`. The gap between the two is the overdue pool.
- **Churn is silent.** No event marks that a customer has left; the only signal is time since their last order. That is why CorpPulse measures days since the last invoice.

---

## 2. Invoice status lifecycle

```mermaid
stateDiagram-v2
    [*] --> Pending : invoice issued
    Pending --> Paid : payment received on or before DueDate
    Pending --> Overdue : DueDate passed, PaidDate still NULL
    Overdue --> Paid : late payment received
    Paid --> [*]

    note right of Overdue
        Overdue invoices feed the overdue receivables pool (BR-08).
        Days overdue = reference date - DueDate (BR-10).
    end note
    note left of Pending
        Data quality risk (FRD A-01): if the ERP
        never moves a past-due invoice to Overdue,
        it is missed. Check DQ-01 catches this.
    end note
```

Database constraint DI-04 guarantees that `Paid` always has a `PaidDate`, and that `Pending` and `Overdue` never do.

---

## 3. Dashboard request flow

```mermaid
sequenceDiagram
    autonumber
    actor U as User (CFO)
    participant C as DashboardController
    participant DB as SQL Server views
    participant S as ExecutiveSummaryService
    participant M as MemoryCache
    participant AI as Claude API

    U->>C: GET /
    C->>DB: vw_ProfitabilityAnalysis
    C->>DB: vw_OverdueReceivables
    C->>DB: vw_CustomerChurnRisk
    DB-->>C: rows (AsNoTracking)
    Note over C: Sort in C# (FR-06)<br/>KPIs derived from the same lists (FR-04)
    C->>S: GenerateAsync(model)

    alt No API key configured
        S-->>C: null
    else Key configured
        S->>S: Build aggregate-only facts (no customer names)
        S->>M: Look up SHA-256 of facts
        alt Cache hit
            M-->>S: cached summary
        else Cache miss
            S->>AI: Messages request (effort: low, fallbacks: default)
            alt Success
                AI-->>S: summary text
                S->>M: store for 60 min
            else Error, timeout or refusal
                AI-->>S: exception or refusal
                Note over S: log, return null (FR-07 AC-4)
            end
        end
        S-->>C: summary or null
    end

    C-->>U: Dashboard (KPIs, charts, tables, summary or "not configured")
```

**Key point:** every branch of the request ends with a fully rendered dashboard. The AI provider can make the summary card empty, but it can never take the page down (NFR-01).
