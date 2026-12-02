/* =====================================================================
   CorpPulse - Sprint 2: Ad-hoc analysis queries (answering the core question)
   "Revenue is growing - why is net margin eroding and cash flow blocked?"
   ===================================================================== */
USE CorpPulseDB;
GO

-- Q1. Monthly trend: revenue vs. margin vs. average discount.
--     Expect: revenue up, margin down, discount up -> margin erosion.
SELECT
    DATEFROMPARTS(YEAR(i.InvoiceDate), MONTH(i.InvoiceDate), 1)                       AS [Month],
    CAST(SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS DECIMAL(18,2))       AS NetRevenue,
    CAST(SUM(d.Quantity * (d.UnitPrice * (1 - d.DiscountRate) - d.UnitCostAtSale)) * 100.0
         / SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS DECIMAL(9,2))      AS MarginPercent,
    CAST(AVG(d.DiscountRate) * 100 AS DECIMAL(9,2))                                   AS AvgDiscountPercent
FROM dbo.Invoices i
INNER JOIN dbo.InvoiceDetails d ON d.InvoiceId = i.InvoiceId
GROUP BY DATEFROMPARTS(YEAR(i.InvoiceDate), MONTH(i.InvoiceDate), 1)
ORDER BY [Month];
GO

-- Q2. Discount bands: at which discount level do lines start losing money?
SELECT
    CASE WHEN d.DiscountRate < 0.10 THEN '0-10%'
         WHEN d.DiscountRate < 0.20 THEN '10-20%'
         ELSE '20%+' END                                                              AS DiscountBand,
    COUNT(*)                                                                          AS LineCount,
    SUM(CASE WHEN d.UnitPrice * (1 - d.DiscountRate) < d.UnitCostAtSale THEN 1 ELSE 0 END) AS LossMakingLines,
    CAST(SUM(d.Quantity * (d.UnitPrice * (1 - d.DiscountRate) - d.UnitCostAtSale)) AS DECIMAL(18,2)) AS NetProfit
FROM dbo.InvoiceDetails d
GROUP BY CASE WHEN d.DiscountRate < 0.10 THEN '0-10%'
              WHEN d.DiscountRate < 0.20 THEN '10-20%'
              ELSE '20%+' END
ORDER BY DiscountBand;
GO

-- Q3. Cash-flow picture: how much invoiced revenue is not yet cash?
WITH InvoiceTotals AS (
    SELECT i.InvoiceId, i.Status,
           SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS Amount
    FROM dbo.Invoices i
    INNER JOIN dbo.InvoiceDetails d ON d.InvoiceId = i.InvoiceId
    GROUP BY i.InvoiceId, i.Status
)
SELECT
    Status,
    COUNT(*)                                                              AS InvoiceCount,
    CAST(SUM(Amount) AS DECIMAL(18,2))                                    AS Amount,
    CAST(SUM(Amount) * 100.0 / SUM(SUM(Amount)) OVER () AS DECIMAL(9,2))  AS ShareOfTotalPercent
FROM InvoiceTotals
GROUP BY Status;
GO

-- Q4. Average days to collect (paid invoices) by segment - a simple DSO proxy.
SELECT
    c.Segment,
    AVG(DATEDIFF(DAY, i.InvoiceDate, i.PaidDate) * 1.0) AS AvgDaysToCollect,
    SUM(CASE WHEN i.PaidDate > i.DueDate THEN 1 ELSE 0 END) AS PaidLateCount,
    COUNT(*)                                                AS PaidCount
FROM dbo.Invoices i
INNER JOIN dbo.Customers c ON c.CustomerId = i.CustomerId
WHERE i.Status = 'Paid'
GROUP BY c.Segment;
GO
