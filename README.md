# CorpPulse — Corporate Financial Health & Risk Analysis

CorpPulse is a financial analytics system for a fictional B2B IT company, **NovaTech Bilişim A.Ş.** It turns twelve months of invoice, customer and product data into three risk signals (margin erosion, collection risk and customer churn) and presents them on a management dashboard with an AI-generated CFO summary.

> **Stack:** MS SQL Server · T-SQL views · ASP.NET Core MVC (.NET 8) · EF Core 8 · Chart.js · Power BI (DAX) · Python (test data) · Claude API (executive summary)
>
> **Docs:** [Executive summary (1 page)](docs/executive-summary.md) · [Functional Requirements (FRD)](docs/FRD.md) · [Process flows](docs/process-flow.md) · [Analysis workbook (Excel)](reports/CorpPulse_Analysis.xlsx) · [Power BI report](powerbi/CorpPulse.pbix)

![Financial health dashboard: net revenue, margin, overdue receivables, churn risk, margin by product and segment](docs/screenshots/dashboard.png)

*Screenshot taken without an API key, so the AI summary card shows its "not configured" state; the rest of the dashboard does not depend on it.*

<details>
<summary><b>More screens</b>: collections</summary>

**Collections.** Open invoices, oldest due date first, with a data-quality check that flags invoices still marked "not yet due" after their due date. (The user interface is in Turkish.)
![Collections](docs/screenshots/payments.png)
</details>

---

## 1. Business Problem

NovaTech's management sees revenue climbing every quarter, yet the bank balance doesn't follow. The question this project answers:

> **"Revenue is growing — so why is net profit margin eroding, and why is cash flow blocked?"**

Answering it requires three questions that a revenue report can't answer:

| Question | Risk | Who acts on it |
|---|---|---|
| Which products and segments are we selling at a loss after discounts? | Hidden loss / margin erosion | Sales & pricing |
| How much invoiced revenue has not turned into cash, and who owes it? | Collection risk | Finance / credit control |
| Which customers have gone quiet and are likely to leave? | Churn | Account management |

---

## 2. Architecture & Data Model

```mermaid
flowchart LR
    PY["generate_data.py<br/>(synthetic data, fixed seed)"] -->|02_seed_data.sql| DB[(CorpPulseDB<br/>SQL Server)]
    DB --> V1[vw_ProfitabilityAnalysis]
    DB --> V2[vw_OverdueReceivables]
    DB --> V3[vw_CustomerChurnRisk]
    V1 & V2 & V3 -->|EF Core keyless entities| C[DashboardController]
    C -->|aggregates only, no customer names| AI[ExecutiveSummaryService<br/>Claude API]
    AI --> C
    C --> UI[Dashboard<br/>KPI cards · Chart.js · tables]
```

**Design decisions**

- **Business logic lives in SQL views.** Every rule (margin thresholds, the overdue pool, churn windows) is defined once in T-SQL. The web layer reads the views through EF Core `[Keyless]` entities mapped with `ToView(...)`, so EF never tries to create or migrate them. An analyst can run the same views in SSMS and get the same numbers the dashboard shows.
- **Sorting happens in C#, not in the views.** SQL Server does not guarantee row order from a view (it rejects `ORDER BY` there without `TOP`), so each list is ordered by the controller.
- **KPIs are derived from the same lists as the tables**, inside the view model, so a card can never disagree with the table below it.
- **The AI layer is optional and isolated.** With no API key, or if the API fails, the dashboard still renders; the summary card just says it is off.

### Data model

```mermaid
erDiagram
    Customers ||--o{ Invoices : "is billed"
    Invoices  ||--|{ InvoiceDetails : "contains"
    Products  ||--o{ InvoiceDetails : "sold as"

    Customers {
        int CustomerId PK
        nvarchar CompanyName
        varchar Segment "Enterprise | SME"
        nvarchar Industry
        date CreatedDate
        bit IsActive
    }
    Products {
        int ProductId PK
        nvarchar ProductName
        nvarchar Category
        decimal UnitCost
        decimal ListPrice
    }
    Invoices {
        int InvoiceId PK
        int CustomerId FK
        date InvoiceDate
        date DueDate
        date PaidDate "NULL = unpaid"
        varchar Status "Paid | Pending | Overdue"
    }
    InvoiceDetails {
        int DetailId PK
        int InvoiceId FK
        int ProductId FK
        int Quantity
        decimal UnitPrice
        decimal DiscountRate "0.15 = 15%"
        decimal UnitCostAtSale "cost snapshot"
    }
```

Notes on the model:

- **`UnitCostAtSale` is a snapshot.** Profit is computed from the cost at the moment of sale, not from today's `Products.UnitCost`. Supplier costs rise during the year, and using the current cost would rewrite history.
- **Constraints enforce the business rules in the data itself.** `CHECK` constraints cover the segment and status values and require `DueDate >= InvoiceDate`. Another one requires that `Status = 'Paid'` and a non-null `PaidDate` always occur together.

---

## 3. Key Business Rules & SQL

The reference date is fixed at **2026-12-01** in every query, so results are reproducible.

| # | Rule | Logic | View |
|---|---|---|---|
| 1 | **Margin erosion** | Net profit after discount `< 0` → `KRITIK ZARAR` (critical loss)<br/>Margin `< 10%` → `DUSUK MARJ RISKI` (low-margin risk)<br/>Otherwise → `SAGLIKLI` (healthy) | `vw_ProfitabilityAnalysis` |
| 2 | **Collection risk** | Past-due, unpaid invoices (`Status = 'Overdue'`) form the overdue receivables pool | `vw_OverdueReceivables` |
| 3 | **Churn** | No invoice in the last 90 days → `YUKSEK KAYIP RISKI` (high churn risk)<br/>60–90 days → `UYARI - TAKIP ET` (warning – follow up)<br/>Otherwise → `AKTIF` (active) | `vw_CustomerChurnRisk` |

Line-level financials used throughout:

```sql
NetRevenue = Quantity * UnitPrice * (1 - DiscountRate)
NetProfit  = NetRevenue - Quantity * UnitCostAtSale
Margin %   = NetProfit * 100.0 / NULLIF(NetRevenue, 0)   -- NULLIF avoids divide-by-zero
```

### SQL techniques worth noting

**Join fan-out and `COUNT(DISTINCT)`.** An invoice with three lines appears three times after joining `InvoiceDetails`. An earlier version of the overdue view used `COUNT(i.InvoiceId)` and was silently counting *lines*, not invoices. The fix:

```sql
COUNT(DISTINCT i.InvoiceId) AS OverdueInvoiceCount   -- not COUNT(i.InvoiceId)
```

Verified: the view now totals 133 overdue invoices, matching `SELECT COUNT(*) FROM Invoices WHERE Status = 'Overdue'`.

**Aggregate in a CTE first, then roll up.** The churn view computes each invoice's total in one CTE, then aggregates per customer in a second. Joining details directly to customers would inflate `TotalOrders` by the line count.

**`LEFT JOIN` for churn.** A customer with *zero* invoices is the highest churn risk. An `INNER JOIN` would silently drop them from the result; `LEFT JOIN` keeps them, with `LastOrderDate = NULL` mapped to `YUKSEK KAYIP RISKI`.

Full scripts: [`database/03_views.sql`](database/03_views.sql). Ad-hoc analysis (monthly trend, discount bands, cash position, days-to-collect): [`database/04_analysis_queries.sql`](database/04_analysis_queries.sql).

---

## 4. Key Findings

*Figures come from the synthetic dataset (50 customers, 6 products, 1,000 invoices, 2,012 invoice lines; Dec 2025 – Nov 2026).*

**Revenue up, margin down.** Monthly net revenue grew from **₺1.02M** (Dec 2025) to **₺5.72M** (Nov 2026). Over the same period, net margin fell from **51.5% to 42.8%** and the average discount rose from **10.1% to 14.8%**. Full-year: **₺51.4M** revenue at a **46.2%** margin.

**One product is destroying value.** *POS Terminal Hardware* is the only product flagged `KRITIK ZARAR`, and in both segments:

| Segment | Net revenue | Net profit | Margin | Avg. discount | Loss-making lines |
|---|---:|---:|---:|---:|---:|
| Enterprise | ₺1.45M | −₺182K | −12.5% | 21.9% | 132 of 133 |
| SME | ₺4.13M | −₺37K | −0.9% | 13.0% | 201 of 342 |

The list margin is only 15%, so any discount above roughly 10–15% (as supplier costs rise) produces a loss. Its share of revenue also grew from **7.9%** (Dec–Feb) to **14.0%** (Sep–Nov), so the loss-maker is a larger part of each month's sales. Every other product line stays above a 43% margin.

**Cash is stuck in receivables.** **₺7.11M (13.8% of revenue)** is overdue across 133 invoices and 47 customers. A further 11.4% is invoiced but not yet due. The risk is concentrated:
- **SME customers hold 88%** of the overdue amount (₺6.26M).
- The **top three debtors account for 27%** of it.
- The oldest overdue invoice is **304 days** past due.

**Churn is visible before it shows up in revenue.** **5 customers** have placed no order for 102–110 days (`YUKSEK KAYIP RISKI`), together worth **₺5.07M** of annual revenue. One more is in the 60–90 day warning window.

### Data entry with live Excel copies

The web app also covers the order-to-cash steps that feed the analysis. It has four entry screens:

| Screen | What it does | Business rules applied on save |
|---|---|---|
| **Faturalar** (invoices) | Pick a customer and add product lines, with a live net/profit preview | Due date = invoice date + 60 days (Enterprise) or + 30 days (SME). `UnitCostAtSale` is snapshotted from the product. A line sold below cost is highlighted and cannot be saved without an explicit confirmation. |
| **Tahsilat** (payments) | Record a payment; list open invoices oldest-due first | Status and `PaidDate` change together. The update is atomic, so a payment recorded twice at the same moment is rejected once. Also flags and fixes past-due invoices still marked `Pending` (data-quality check DQ-01). |
| **Müşteriler** (customers) | Add, edit or deactivate customers | Unique company names. Inactive customers cannot be invoiced. |
| **Ürünler** (products) | Add or edit products, cost and list price | Changing a cost does not rewrite past invoices. |

Each screen keeps its own Excel file up to date in `reports/live/`: `Faturalar.xlsx`, `Tahsilatlar.xlsx`, `Musteriler.xlsx` and `Urunler.xlsx`. Each file is downloadable from its screen.

```mermaid
sequenceDiagram
    actor U as User
    participant C as Controller
    participant DB as SQL Server
    participant Q as ExcelSync queue
    participant W as ExcelSyncWorker
    U->>C: Save form
    C->>DB: SaveChanges (one transaction)
    C->>Q: Request(Invoices, Payments, ...)
    C-->>U: Redirect (no wait for Excel)
    W->>Q: read (300 ms debounce)
    W->>DB: query the full table
    W->>W: build .xlsx, write temp file, swap
    alt File open in Excel (locked)
        W->>Q: retry in 15 s, screen shows a warning
    end
```

**Why the database writes first and Excel is rebuilt afterwards, instead of appending rows straight into the .xlsx:**
- An Excel file that someone has open is locked. A direct write would fail, and the entry would be lost.
- Two users saving at the same moment would overwrite each other's rows.
- Rebuilding from the database is idempotent: if one write fails, the next one still produces the complete, correct file.

This was tested by holding `Faturalar.xlsx` locked while editing a customer. The screen showed the warning, and the file caught up automatically about 15 s after the lock was released.

### Power BI report

![Power BI report: KPI cards, monthly revenue and margin, profit by product, top 10 overdue customers](docs/screenshots/powerbi.png)

[`powerbi/CorpPulse.pbix`](powerbi/CorpPulse.pbix) answers the same management question on one page, with a segment slicer. It imports the four tables from [`CorpPulse_PowerBI_Veri.xlsx`](powerbi/CorpPulse_PowerBI_Veri.xlsx), so it opens without SQL Server. The model has four one-to-many relationships, a DAX calendar table and six DAX measures.

The totals match the SQL views: ₺51.38M net revenue, 46.2% margin, ₺7.11M overdue across 133 invoices, and 5 high-churn-risk customers. Build steps and DAX (in Turkish): [`PowerBI_Rehber.md`](powerbi/PowerBI_Rehber.md). To refresh the data, point the source at your local copy of the workbook.

### Analysis workbook (Excel)

[`reports/CorpPulse_Analysis.xlsx`](reports/CorpPulse_Analysis.xlsx) is the hand-off file for finance and management. Labels are in Turkish. It has three kinds of sheets:

- **Data sheets** (`Veri_*`): the raw invoice lines, overdue invoices and customers, pulled from the database.
- **Analysis sheets:** trend, profitability, scenario, aging, at-risk customers and a summary. Every number is an Excel formula over the data sheets (`SUMIFS`, `COUNTIFS`, `INDEX/MATCH`), never a pasted result, so any figure can be traced back to its invoice lines.
- **`Varsayımlar` sheet:** the levers (reference date, churn thresholds, margin threshold and two discount caps). Changing one recalculates the whole workbook, for example to test a 7% POS discount cap.

Regenerate the workbook after the data changes:

```powershell
pip install openpyxl pyodbc
python scripts\export_analysis_xlsx.py --server .\SQLEXPRESS
```

The dashboard also has an **Excel'e aktar** button (`GET /Dashboard/Export`, built with ClosedXML). It downloads the KPIs and the three tables as an .xlsx with filterable Excel tables, in the same sort order as the page. The two files have different jobs: the dashboard export is a quick data dump of what is on screen, while the analysis workbook is the traceable, formula-driven model.

The analysis workbook requires Excel 2019 or Microsoft 365, because one column uses `MAXIFS`. Verified: all 977 analysis formulas evaluate without errors, and the totals match the SQL views (₺51,377,194 revenue; ₺7,107,346 overdue; −₺219,273 POS loss; +₺377,045 with a 10% cap).

**Recommended actions**
1. Put a discount floor on POS hardware (or reprice it) and require approval for Enterprise discounts above 10%.
2. Tighten SME credit terms and start collection calls with the top three debtors.
3. Assign account managers to the five silent customers before they formally leave.

---

## 5. How to Run

### Prerequisites
- SQL Server (Express is fine) with `sqlcmd`
- .NET 8 SDK or later, with the .NET 8 runtime
- Python 3.10+ — only if you want to regenerate the test data

### 1. Create and load the database

Run from the repository root. Replace `.\SQLEXPRESS` with your server name (for example `localhost`).

```powershell
sqlcmd -S .\SQLEXPRESS -E -C -i database\01_create_tables.sql
sqlcmd -S .\SQLEXPRESS -E -C -f 65001 -i database\02_seed_data.sql
sqlcmd -S .\SQLEXPRESS -E -C -i database\03_views.sql
```

All three scripts are re-runnable. The seed script clears the tables and inserts explicit IDs with `IDENTITY_INSERT`, so it doesn't depend on empty tables.

*(Optional)* Regenerate the data. It is deterministic (fixed seed), so you get the same numbers:

```powershell
python scripts\generate_data.py
```

### 2. Configure and run the web app

If your SQL Server name differs, update `ConnectionStrings:DefaultConnection` in `CorpPulseWeb/appsettings.json`. Then run:

```powershell
dotnet run --project CorpPulseWeb
```

Open the URL printed in the console. The dashboard is the start page.

### 3. (Optional) Enable the AI executive summary

The summary is generated with the Claude API and is fully optional. The API key is **never** stored in `appsettings.json`. Use user-secrets:

```powershell
dotnet user-secrets set "Anthropic:ApiKey" "<your-key>" --project CorpPulseWeb
```

Or set the `ANTHROPIC_API_KEY` environment variable instead. The feature is off by default, because it sends summary figures to an external API: also set `Anthropic:Enabled` to `true`.

How the summary is generated:
- **Data sent:** only aggregated figures (product × segment margins, segment-level receivables, churn status counts). No customer names leave the system.
- **Caching:** the summary is cached for 60 minutes and keyed by a hash of the input figures, so page refreshes don't trigger new API calls.
- **Failure handling:** if the key is missing or the call fails, the card shows a "not configured" note and the rest of the dashboard works normally.

### 4. (Optional) Daily load

`scripts/daily_load.py` loads one day of invoices from the ERP export and checks it, in one transaction:

```powershell
pip install pyodbc
python scripts\daily_load.py --date 2026-12-01 --server .\SQLEXPRESS --dry-run   # check only, then roll back
python scripts\daily_load.py --date 2026-12-01 --server .\SQLEXPRESS
```

- **Validation:** a bad invoice is rejected as a whole and written to `rejected.csv` with the reason. The sample day has one on purpose: a discount typed as `15` instead of `0.15`. If more than 10% are rejected, nothing is loaded.
- **Status is derived from the dates**, so a past-due invoice can no longer stay `Pending` (FRD A-01, DQ-01).
- **Safe to re-run:** a second run of the same day changes nothing. If a check fails after the load, everything is rolled back.
- **Tests:** `python -m unittest discover tests`. The 8 tests run on an in-memory SQLite copy of the seed data. They cover the rules, not the SQL Server connection.

To run it every morning, create a Windows Task Scheduler job that starts `python scripts\daily_load.py` in the repository folder. Without `--date` it loads today's folder.

The findings in this README are for the seed data. After a real load the totals change; run `02_seed_data.sql` again to get them back.

---

## Project Structure

```
CorpPulse/
├── database/
│   ├── 01_create_tables.sql      # schema, constraints, indexes
│   ├── 02_seed_data.sql          # generated by scripts/generate_data.py
│   ├── 03_views.sql              # the three analysis views (business rules)
│   ├── 04_analysis_queries.sql   # ad-hoc analysis behind the findings
│   └── 05_management_analysis.sql # step-by-step analysis for the management report
├── docs/
│   ├── executive-summary.md      # one page for management: problem, findings, actions
│   ├── FRD.md                    # requirements, business rules, traceability
│   └── process-flow.md           # order-to-cash, invoice lifecycle, request flow
├── data/incoming/2026-12-01/     # sample ERP export for the daily load
├── powerbi/                      # Power BI report, its data file, theme and build guide
├── reports/
│   └── CorpPulse_Analysis.xlsx   # formula-driven analysis workbook for management
├── scripts/
│   ├── daily_load.py             # validates and loads one day of invoices
│   ├── generate_data.py          # synthetic data with hidden scenarios
│   └── export_analysis_xlsx.py   # builds the Excel workbook from CorpPulseDB
├── tests/test_daily_load.py      # tests for the daily load
└── CorpPulseWeb/                 # ASP.NET Core MVC (.NET 8)
    ├── Controllers/DashboardController.cs
    ├── Controllers/{Invoices,Payments,Customers,Products,Excel}Controller.cs
    ├── Models/Entities.cs, FormModels.cs
    ├── Services/ExcelSync.cs         # queue + background worker for the live Excel files
    ├── Data/CorpPulseContext.cs
    ├── Models/AnalysisModels.cs
    ├── Services/ExecutiveSummaryService.cs
    ├── Services/DashboardExcelExporter.cs
    └── Views/Dashboard/Index.cshtml
```

> The dashboard UI and the status labels are in Turkish, the company's working language. English meanings are given in the business rules table above.
