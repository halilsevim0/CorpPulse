/* =====================================================================
   CorpPulse - Sprint 3: Analysis Views (read by CorpPulseWeb via EF Core)
   Reference date is fixed to '2026-12-01' so results are reproducible.
   Explicit CASTs give every column a stable type for the C# models.
   ===================================================================== */
USE CorpPulseDB;
GO

/* ---------------------------------------------------------------------
   1) Margin erosion: profitability per Product x Segment
      Line-level math:  NetRevenue = Qty * UnitPrice * (1 - DiscountRate)
                        NetProfit  = NetRevenue - Qty * UnitCostAtSale
      UnitCostAtSale (not Products.UnitCost) is used, because the cost
      at the time of sale is what actually hit the P&L.
   --------------------------------------------------------------------- */
CREATE OR ALTER VIEW dbo.vw_ProfitabilityAnalysis
AS
WITH LineFinancials AS (
    SELECT
        p.ProductName,
        c.Segment,
        d.Quantity,
        d.Quantity * d.UnitPrice * (1 - d.DiscountRate)  AS NetRevenue,
        d.Quantity * d.UnitCostAtSale                    AS NetCost
    FROM dbo.InvoiceDetails d
    INNER JOIN dbo.Invoices  i ON i.InvoiceId  = d.InvoiceId
    INNER JOIN dbo.Customers c ON c.CustomerId = i.CustomerId
    INNER JOIN dbo.Products  p ON p.ProductId  = d.ProductId
),
Aggregated AS (
    SELECT
        ProductName,
        Segment,
        SUM(Quantity)               AS TotalUnitsSold,
        SUM(NetRevenue)             AS NetRevenue,
        SUM(NetRevenue - NetCost)   AS NetProfit
    FROM LineFinancials
    GROUP BY ProductName, Segment
)
SELECT
    ProductName,
    Segment,
    CAST(TotalUnitsSold AS INT)                                        AS TotalUnitsSold,
    CAST(NetRevenue     AS DECIMAL(18,2))                              AS NetRevenue,
    CAST(NetProfit      AS DECIMAL(18,2))                              AS NetProfit,
    CAST(NetProfit * 100.0 / NULLIF(NetRevenue, 0) AS DECIMAL(9,2))    AS ProfitMarginPercent,
    CAST(CASE
            WHEN NetProfit < 0                                   THEN 'KRITIK ZARAR'
            WHEN NetProfit * 100.0 / NULLIF(NetRevenue, 0) < 10  THEN 'DUSUK MARJ RISKI'
            ELSE 'SAGLIKLI'
         END AS VARCHAR(20))                                           AS FinancialStatus
FROM Aggregated;
GO

/* ---------------------------------------------------------------------
   2) Collection risk: overdue receivables per customer
      FIX: joining InvoiceDetails multiplies each invoice by its line
      count, so COUNT(i.InvoiceId) counted LINES. COUNT(DISTINCT ...)
      counts invoices. SUM is still correct because each line's own
      amount is summed exactly once.
   --------------------------------------------------------------------- */
CREATE OR ALTER VIEW dbo.vw_OverdueReceivables
AS
SELECT
    c.CompanyName,
    c.Segment,
    c.Industry,
    CAST(COUNT(DISTINCT i.InvoiceId) AS INT)                                      AS OverdueInvoiceCount,
    CAST(SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS DECIMAL(18,2))   AS TotalOverdueAmount,
    CAST(MAX(DATEDIFF(DAY, i.DueDate, '2026-12-01')) AS INT)                      AS MaxDaysOverdue
FROM dbo.Customers c
INNER JOIN dbo.Invoices       i ON i.CustomerId = c.CustomerId   -- INNER: only customers that HAVE overdue invoices
INNER JOIN dbo.InvoiceDetails d ON d.InvoiceId  = i.InvoiceId
WHERE i.Status = 'Overdue'
GROUP BY c.CustomerId, c.CompanyName, c.Segment, c.Industry;     -- CustomerId: two firms may share a name
GO

/* ---------------------------------------------------------------------
   3) Churn risk: days since last invoice per active customer
      - Invoice totals are computed per invoice FIRST (CTE), then rolled up
        per customer. Joining details directly would inflate TotalOrders.
      - LEFT JOIN keeps customers with zero invoices; they are the
        highest churn risk and an INNER JOIN would silently hide them.
   --------------------------------------------------------------------- */
CREATE OR ALTER VIEW dbo.vw_CustomerChurnRisk
AS
WITH InvoiceTotals AS (
    SELECT
        i.InvoiceId,
        i.CustomerId,
        i.InvoiceDate,
        SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS InvoiceAmount
    FROM dbo.Invoices i
    INNER JOIN dbo.InvoiceDetails d ON d.InvoiceId = i.InvoiceId
    GROUP BY i.InvoiceId, i.CustomerId, i.InvoiceDate
),
CustomerStats AS (
    SELECT
        CustomerId,
        MAX(InvoiceDate)    AS LastOrderDate,
        COUNT(*)            AS TotalOrders,
        SUM(InvoiceAmount)  AS TotalRevenue
    FROM InvoiceTotals
    GROUP BY CustomerId
)
SELECT
    c.CompanyName,
    c.Segment,
    s.LastOrderDate,
    DATEDIFF(DAY, s.LastOrderDate, '2026-12-01')                       AS DaysSinceLastOrder,
    CAST(ISNULL(s.TotalOrders, 0) AS INT)                              AS TotalOrders,
    CAST(ISNULL(s.TotalRevenue, 0) AS DECIMAL(18,2))                   AS TotalRevenueGenerated,
    CAST(CASE
            WHEN s.LastOrderDate IS NULL
              OR DATEDIFF(DAY, s.LastOrderDate, '2026-12-01') > 90       THEN 'YUKSEK KAYIP RISKI'
            WHEN DATEDIFF(DAY, s.LastOrderDate, '2026-12-01') >= 60      THEN 'UYARI - TAKIP ET'
            ELSE 'AKTIF'
         END AS VARCHAR(20))                                           AS CustomerHealth
FROM dbo.Customers c
LEFT JOIN CustomerStats s ON s.CustomerId = c.CustomerId
WHERE c.IsActive = 1;
GO
