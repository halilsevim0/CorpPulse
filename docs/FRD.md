# Functional Requirements Document — CorpPulse

| | |
|---|---|
| **Product** | CorpPulse — Corporate Financial Health & Risk Analysis |
| **Client (fictional)** | NovaTech Bilişim A.Ş. (B2B IT products & services) |
| **Version** | 1.0 |
| **Status** | Implemented (v1 scope) |
| **Related** | [README](../README.md) · [Process flows](process-flow.md) |

---

## 1. Purpose

NovaTech's revenue has grown every quarter for the past year, but net profit margin is falling and the company is short of cash. Existing reporting shows revenue only, so management cannot see where the margin is lost or where the cash is stuck.

CorpPulse answers one question for the CFO and the management team:

> **"Revenue is growing — so why is net profit margin eroding, and why is cash flow blocked?"**

This document defines what the system must do to answer it: the data it uses, the business rules it applies, the outputs it produces, and how each requirement is verified.

## 2. Scope

### In scope (v1)
- Profitability analysis by **product × customer segment**, after discounts, flagging loss-making and low-margin combinations.
- An **overdue receivables** view per customer: how much is past due, across how many invoices, and how late.
- **Churn risk** classification per customer, based on how long they have gone without an order.
- A web **dashboard** with headline KPIs, two charts and three detail tables.
- An optional **AI-generated executive summary** for the CFO.

### Out of scope (v1)
- Data entry or editing. The system is read-only; invoices come from the source ERP.
- Cash-flow forecasting and budgeting.
- Credit notes, returns, partial payments and multi-currency (all amounts are in TRY).
- User authentication and role-based access control (see §9, Future work).

## 3. Stakeholders & Users

| Stakeholder | Interest | Primary use of CorpPulse |
|---|---|---|
| CFO | Margin and liquidity | KPI cards and AI summary; decides pricing and credit policy |
| Sales Director | Discount discipline, product mix | Profitability table and margin chart |
| Credit Control / Finance | Collecting receivables | Overdue receivables table, sorted by exposure |
| Account Managers | Customer retention | Churn risk table, highest-risk customers first |
| Data / BI team | Correctness and maintainability | SQL views as the single source of business logic |

## 4. Data Requirements

### 4.1 Source entities

| Entity | Grain | Key fields used | Notes |
|---|---|---|---|
| `Customers` | One row per customer | `Segment` (Enterprise / SME), `Industry`, `IsActive` | Only active customers are assessed for churn |
| `Products` | One row per product | `ProductName`, `Category`, `UnitCost`, `ListPrice` | Catalogue data |
| `Invoices` | One row per invoice | `InvoiceDate`, `DueDate`, `PaidDate`, `Status` | `Status` ∈ {Paid, Pending, Overdue} |
| `InvoiceDetails` | One row per invoice line | `Quantity`, `UnitPrice`, `DiscountRate`, `UnitCostAtSale` | `UnitCostAtSale` is a cost snapshot taken at the time of sale |

### 4.2 Data integrity rules (enforced by the database)

| ID | Rule | Mechanism |
|---|---|---|
| DI-01 | `Segment` must be `Enterprise` or `SME` | `CHECK` constraint |
| DI-02 | `Status` must be `Paid`, `Pending` or `Overdue` | `CHECK` constraint |
| DI-03 | `DueDate` ≥ `InvoiceDate` | `CHECK` constraint |
| DI-04 | `Status = 'Paid'` if and only if `PaidDate` is filled | `CHECK` constraint |
| DI-05 | `DiscountRate` is between 0 and 1 | `CHECK` constraint |
| DI-06 | `Quantity` > 0 | `CHECK` constraint |
| DI-07 | Every invoice line references an existing invoice and product; every invoice references an existing customer | Foreign keys |

### 4.3 Reference date

All time-based calculations (days overdue, days since last order) use a **fixed reference date of 2026-12-01**. This makes results reproducible for analysis and testing. In production it would be replaced by the report run date (see §9).

## 5. Business Rules

### 5.1 Financial calculations (line level)

| ID | Measure | Definition |
|---|---|---|
| BR-01 | Net revenue | `Quantity × UnitPrice × (1 − DiscountRate)` |
| BR-02 | Net cost | `Quantity × UnitCostAtSale` |
| BR-03 | Net profit | Net revenue − Net cost |
| BR-04 | Profit margin % | Net profit × 100 / Net revenue; undefined (NULL) when net revenue is 0 |

Revenue is **accrual-based**: an invoice counts as revenue when it is issued, whether or not it has been paid.

### 5.2 Margin erosion classification (per product × segment)

| ID | Condition (evaluated in order) | Status |
|---|---|---|
| BR-05 | Net profit < 0 | `KRITIK ZARAR` (critical loss) |
| BR-06 | Margin < 10% | `DUSUK MARJ RISKI` (low-margin risk) |
| BR-07 | Otherwise | `SAGLIKLI` (healthy) |

### 5.3 Collection risk

| ID | Rule |
|---|---|
| BR-08 | An invoice is in the **overdue receivables pool** when `Status = 'Overdue'`. |
| BR-09 | Overdue amount is the sum of net revenue (BR-01) over the lines of overdue invoices. |
| BR-10 | Days overdue = reference date − `DueDate`. For each customer, the maximum across their overdue invoices is reported. |

### 5.4 Churn risk (per active customer)

| ID | Condition (evaluated in order) | Status |
|---|---|---|
| BR-11 | No invoice ever, **or** more than 90 days since the last invoice | `YUKSEK KAYIP RISKI` (high churn risk) |
| BR-12 | 60 to 90 days since the last invoice (inclusive) | `UYARI - TAKIP ET` (warning – follow up) |
| BR-13 | Fewer than 60 days | `AKTIF` (active) |

## 6. Functional Requirements

Each requirement has acceptance criteria that can be checked against the delivered system with the provided test data.

### 6.1 Analysis layer (database)

**FR-01 — Profitability analysis.** The system shall provide net revenue, net profit, margin and units sold for every product × segment combination, classified per BR-05 to BR-07.
- AC-1: Every product × segment combination that has sales appears exactly once.
- AC-2: The sum of `NetRevenue` across all rows equals total net revenue computed directly from `InvoiceDetails` with BR-01.
- AC-3: A combination with negative net profit shows `KRITIK ZARAR`, whatever its margin.

**FR-02 — Overdue receivables.** The system shall list each customer with at least one overdue invoice, with their overdue invoice count, overdue amount and maximum days overdue.
- AC-1: Customers with no overdue invoices do not appear.
- AC-2: `OverdueInvoiceCount` counts **invoices**, not invoice lines. The sum across customers equals `COUNT(*)` of invoices with `Status = 'Overdue'`.
- AC-3: Customers with the same company name are not merged; grouping is by customer ID.

**FR-03 — Churn risk.** The system shall classify every active customer per BR-11 to BR-13 and report their last order date, days since it, total orders and total revenue.
- AC-1: Every active customer appears, **including customers with no invoices** (classified `YUKSEK KAYIP RISKI`).
- AC-2: `TotalOrders` counts invoices, not invoice lines.
- AC-3: Inactive customers (`IsActive = 0`) are excluded.

### 6.2 Dashboard (web application)

**FR-04 — KPI cards.** The dashboard shall show four headline indicators:

| KPI | Definition | Supporting line |
|---|---|---|
| Total net revenue | Sum of FR-01 net revenue | "after discounts, accrual basis" |
| Overall net margin | Total net profit / total net revenue | Total loss from `KRITIK ZARAR` rows |
| Total overdue receivables | Sum of FR-02 overdue amount | Share of revenue, number of customers |
| Customers at churn risk | Count of FR-03 customers not `AKTIF` | Their combined annual revenue |

- AC-1: Each KPI is computed from the same data as the tables on the page, so a card can never disagree with its table.

**FR-05 — Charts.**
- AC-1: A horizontal grouped bar chart shows margin % per product, one bar per segment. A reference line marks the 10% low-margin threshold, and the zero line is visually distinct.
- AC-2: A bar chart shows the 10 customers with the highest overdue amount. The tooltip shows the invoice count and maximum days overdue.
- AC-3: If the charting library cannot load, the page still renders and all data remains available in the tables.

**FR-06 — Detail tables and sort order.**

| Table | Default sort | Rationale |
|---|---|---|
| Profitability | Margin ascending; rows with no margin last | Worst problems first |
| Overdue receivables | Overdue amount descending, then days overdue descending | Largest cash exposure first |
| Churn risk | Days since last order descending; customers with no orders first | Longest silence first |

- AC-1: Each status label is shown as text next to a coloured marker, so meaning never depends on colour alone.

### 6.3 AI executive summary

**FR-07 — CFO summary.** When an AI API key is configured, the dashboard shall show a 3–4 sentence executive summary that explains the main risks and ends with a recommended action.
- AC-1: Only **aggregated figures** are sent to the AI provider: totals, product × segment results, segment-level receivables and churn status counts. No company names or other customer-level fields are sent.
- AC-2: The summary is based on the same figures shown on the dashboard, and the instructions tell the model not to introduce numbers that are not in the input.
- AC-3: The summary is cached for 60 minutes, keyed on a hash of the input figures. Refreshing the page does not trigger a new API call; changed figures do.
- AC-4: If no key is configured, or the call fails (authentication, rate limit, network, timeout, refusal), the dashboard still loads and the summary card shows a "not configured" message. The failure is written to the application log.

## 7. Non-Functional Requirements

| ID | Category | Requirement |
|---|---|---|
| NFR-01 | Availability | The dashboard must not depend on the AI provider; it renders fully without it (FR-07 AC-4). |
| NFR-02 | Security | API keys are never stored in source-controlled files. They come from user-secrets or environment variables. |
| NFR-03 | Privacy | No customer-identifying data leaves the system (FR-07 AC-1). |
| NFR-04 | Reproducibility | A fixed reference date and a fixed random seed for the test data mean identical inputs always produce identical outputs. |
| NFR-05 | Maintainability | Business rules are defined once, in SQL views. The application reads them and does not re-implement them. |
| NFR-06 | Performance | The AI call has a 60-second timeout and at most one retry. Cached summaries return instantly. |
| NFR-07 | Re-runnability | All database scripts can be re-run safely; the seed script does not require empty tables. |

## 8. Assumptions, Constraints & Data Quality Risks

| ID | Item | Impact | Mitigation |
|---|---|---|---|
| A-01 | **Invoice `Status` is maintained by the source ERP.** CorpPulse trusts it and does not recompute it. | If the ERP leaves a past-due, unpaid invoice as `Pending`, it is **missing from the overdue pool** and receivables risk is understated. | Run DQ-01 below before each reporting cycle; in v2, derive overdue status from `DueDate` and `PaidDate`. |
| A-02 | Revenue is accrual-based. | Revenue KPIs include invoices that may never be collected. | The overdue KPI shows the share of revenue that is uncollected. |
| A-03 | A single currency (TRY). | Not suitable for multi-currency customers. | Out of scope for v1. |
| A-04 | Test data is synthetic. | Findings illustrate the method, not a real company. | Stated in the README. |

**DQ-01 — status consistency check** (should return 0 rows):

```sql
SELECT InvoiceId, DueDate, Status
FROM dbo.Invoices
WHERE PaidDate IS NULL
  AND DueDate < '2026-12-01'
  AND Status <> 'Overdue';
```

## 9. Future Work

- Replace the fixed reference date with a report parameter, or `GETDATE()` for live use.
- Add a **monthly trend** chart (revenue vs margin vs average discount). The SQL exists in `04_analysis_queries.sql` (Q1).
- Add role-based access: for example, Credit Control sees receivables only, Sales sees profitability only.
- Add a discount-approval rule that flags Enterprise discounts above 10% before the invoice is issued.
- Add DSO (days sales outstanding) tracking by segment over time.

## 10. Traceability Matrix

| Requirement | Business rules | Implementation | Verified by |
|---|---|---|---|
| FR-01 | BR-01 – BR-07 | `database/03_views.sql` → `vw_ProfitabilityAnalysis` | 12 rows (6 products × 2 segments); POS Terminal Hardware is `KRITIK ZARAR` in both segments |
| FR-02 | BR-08 – BR-10 | `database/03_views.sql` → `vw_OverdueReceivables` | Sum of `OverdueInvoiceCount` = 133 = overdue invoices in `Invoices` |
| FR-03 | BR-11 – BR-13 | `database/03_views.sql` → `vw_CustomerChurnRisk` | 50 customers; the 5 seeded churners (IDs 5, 12, 23, 34, 41) are `YUKSEK KAYIP RISKI` |
| FR-04 | BR-01 – BR-13 | `Models/AnalysisModels.cs` → `DashboardViewModel` | KPI values match SQL totals (net revenue ₺51,377,194; overdue ₺7,107,346) |
| FR-05 | BR-04, BR-06 | `Views/Dashboard/Index.cshtml` | Rendered in a browser; no console errors |
| FR-06 | — | `Controllers/DashboardController.cs` | Worst-margin row first; customers with no orders sorted to the top |
| FR-07 | — | `Services/ExecutiveSummaryService.cs` | No key → "not configured" (HTTP 200); unreachable API → logged, page still renders. A live API call is not yet verified. |
