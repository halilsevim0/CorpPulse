/* =====================================================================
   CorpPulse - Management analysis walkthrough
   A business analyst's workflow: question -> data -> query -> insight -> action.
   Run step by step in SSMS (select a block, F5). Reference date: 2026-12-01.
   ===================================================================== */
USE CorpPulseDB;
GO

/* ---------------------------------------------------------------------
   STEP 1 - The big picture: is the problem real?
   Question : Is revenue growing while margin falls?
   Source   : Invoices + InvoiceDetails (raw tables, monthly grain)
   Read it  : Compare the first and last rows. Revenue and discount
              moving up while margin moves down = margin erosion.
   --------------------------------------------------------------------- */
SELECT
    FORMAT(DATEFROMPARTS(YEAR(i.InvoiceDate), MONTH(i.InvoiceDate), 1), 'yyyy-MM')   AS [Month],
    CAST(SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS DECIMAL(18,0))      AS NetRevenue,
    CAST(SUM(d.Quantity * (d.UnitPrice * (1 - d.DiscountRate) - d.UnitCostAtSale)) * 100.0
         / SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS DECIMAL(5,1))     AS MarginPct,
    CAST(AVG(d.DiscountRate) * 100 AS DECIMAL(5,1))                                  AS AvgDiscountPct
FROM dbo.Invoices i
JOIN dbo.InvoiceDetails d ON d.InvoiceId = i.InvoiceId
GROUP BY DATEFROMPARTS(YEAR(i.InvoiceDate), MONTH(i.InvoiceDate), 1)
ORDER BY [Month];
GO

/* ---------------------------------------------------------------------
   STEP 2 - Where is margin lost?
   Question : Which product x segment combinations lose money?
   Source   : vw_ProfitabilityAnalysis (business rules already applied)
   Read it  : Rows that are not SAGLIKLI are the problem list.
   --------------------------------------------------------------------- */
SELECT ProductName, Segment, NetRevenue, NetProfit, ProfitMarginPercent, FinancialStatus
FROM dbo.vw_ProfitabilityAnalysis
WHERE FinancialStatus <> 'SAGLIKLI'
ORDER BY NetProfit;
GO

/* STEP 2b - Root cause: is it the discount?
   Read it  : For POS, find the discount level at which lines start losing money. */
SELECT
    c.Segment,
    CASE WHEN d.DiscountRate < 0.10 THEN '1) 0-10%'
         WHEN d.DiscountRate < 0.20 THEN '2) 10-20%'
         ELSE '3) 20%+' END                                                        AS DiscountBand,
    COUNT(*)                                                                       AS Lines,
    SUM(CASE WHEN d.UnitPrice * (1 - d.DiscountRate) < d.UnitCostAtSale THEN 1 ELSE 0 END) AS LossLines,
    CAST(SUM(d.Quantity * (d.UnitPrice * (1 - d.DiscountRate) - d.UnitCostAtSale)) AS DECIMAL(18,0)) AS NetProfit
FROM dbo.InvoiceDetails d
JOIN dbo.Products  p ON p.ProductId  = d.ProductId
JOIN dbo.Invoices  i ON i.InvoiceId  = d.InvoiceId
JOIN dbo.Customers c ON c.CustomerId = i.CustomerId
WHERE p.ProductName = 'POS Terminal Hardware'
GROUP BY c.Segment,
         CASE WHEN d.DiscountRate < 0.10 THEN '1) 0-10%'
              WHEN d.DiscountRate < 0.20 THEN '2) 10-20%'
              ELSE '3) 20%+' END
ORDER BY c.Segment, DiscountBand;
GO

/* STEP 2c - What-if: what would a discount cap have earned?
   Assumption: sales volume stays the same (no customer lost because of the cap).
   This is the number a manager asks for: "what is it worth to fix this?" */
WITH Pos AS (
    SELECT d.Quantity, d.UnitPrice, d.DiscountRate, d.UnitCostAtSale
    FROM dbo.InvoiceDetails d
    JOIN dbo.Products p ON p.ProductId = d.ProductId
    WHERE p.ProductName = 'POS Terminal Hardware'
)
SELECT Scenario,
       CAST(SUM(Quantity * (UnitPrice * (1 - Disc) - UnitCostAtSale)) AS DECIMAL(18,0)) AS PosNetProfit
FROM (
    SELECT 'A) Actual'          AS Scenario, Quantity, UnitPrice, UnitCostAtSale, DiscountRate AS Disc FROM Pos
    UNION ALL
    SELECT 'B) Cap at 10%', Quantity, UnitPrice, UnitCostAtSale, IIF(DiscountRate > 0.10, 0.10, DiscountRate) FROM Pos
    UNION ALL
    SELECT 'C) Cap at 5%',  Quantity, UnitPrice, UnitCostAtSale, IIF(DiscountRate > 0.05, 0.05, DiscountRate) FROM Pos
) s
GROUP BY Scenario
ORDER BY Scenario;
GO

/* ---------------------------------------------------------------------
   STEP 3 - Where is the cash?
   Question : How old is the overdue money, and who holds it?
   Source   : Invoices + InvoiceDetails (aging), vw_OverdueReceivables (who)
   Read it  : An "aging report" is the standard finance view. The older
              the bucket, the lower the chance of ever collecting it.
   --------------------------------------------------------------------- */
WITH OverdueInvoices AS (
    SELECT i.InvoiceId,
           DATEDIFF(DAY, i.DueDate, '2026-12-01')                     AS DaysOverdue,
           SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate))      AS Amount
    FROM dbo.Invoices i
    JOIN dbo.InvoiceDetails d ON d.InvoiceId = i.InvoiceId
    WHERE i.Status = 'Overdue'
    GROUP BY i.InvoiceId, i.DueDate
)
SELECT
    CASE WHEN DaysOverdue <= 30 THEN '1) 1-30 days'
         WHEN DaysOverdue <= 60 THEN '2) 31-60 days'
         WHEN DaysOverdue <= 90 THEN '3) 61-90 days'
         ELSE '4) 90+ days' END                                        AS AgingBucket,
    COUNT(*)                                                           AS Invoices,
    CAST(SUM(Amount) AS DECIMAL(18,0))                                 AS Amount,
    CAST(SUM(Amount) * 100.0 / SUM(SUM(Amount)) OVER () AS DECIMAL(5,1)) AS SharePct
FROM OverdueInvoices
GROUP BY CASE WHEN DaysOverdue <= 30 THEN '1) 1-30 days'
              WHEN DaysOverdue <= 60 THEN '2) 31-60 days'
              WHEN DaysOverdue <= 90 THEN '3) 61-90 days'
              ELSE '4) 90+ days' END
ORDER BY AgingBucket;
GO

/* STEP 3b - Concentration: how few customers hold most of it? */
SELECT TOP 5 CompanyName, Segment, OverdueInvoiceCount, TotalOverdueAmount, MaxDaysOverdue,
       CAST(SUM(TotalOverdueAmount) OVER (ORDER BY TotalOverdueAmount DESC) * 100.0
            / SUM(TotalOverdueAmount) OVER () AS DECIMAL(5,1))       AS CumulativeSharePct
FROM dbo.vw_OverdueReceivables
ORDER BY TotalOverdueAmount DESC;
GO

/* ---------------------------------------------------------------------
   STEP 4 - Who is leaving?
   Question : Which customers have gone quiet, and what are they worth?
   Source   : vw_CustomerChurnRisk
   Read it  : Revenue tells you who to call first.
   --------------------------------------------------------------------- */
SELECT CompanyName, Segment, LastOrderDate, DaysSinceLastOrder, TotalOrders, TotalRevenueGenerated, CustomerHealth
FROM dbo.vw_CustomerChurnRisk
WHERE CustomerHealth <> 'AKTIF'
ORDER BY TotalRevenueGenerated DESC;
GO

/* ---------------------------------------------------------------------
   STEP 5 - Connect the risks
   Question : Is anyone on BOTH lists - not paying AND no longer ordering?
   Source   : vw_CustomerChurnRisk JOIN vw_OverdueReceivables
   Read it  : These customers may have already left with our money.
              Their overdue amount is the most at-risk cash in the company.
   Note     : Joined on CompanyName because the views don't expose CustomerId;
              safe here because names are unique in this dataset.
   --------------------------------------------------------------------- */
SELECT ch.CompanyName, ch.DaysSinceLastOrder, ch.CustomerHealth,
       od.OverdueInvoiceCount, od.TotalOverdueAmount, od.MaxDaysOverdue
FROM dbo.vw_CustomerChurnRisk ch
JOIN dbo.vw_OverdueReceivables od ON od.CompanyName = ch.CompanyName
WHERE ch.CustomerHealth <> 'AKTIF'
ORDER BY od.TotalOverdueAmount DESC;
GO
