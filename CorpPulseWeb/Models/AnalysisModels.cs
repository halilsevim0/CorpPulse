using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Models;

// [Keyless]: SQL views have no primary key. EF Core treats these as read-only
// query types: no change tracking, no Add/Update/Remove.
// Property names and types mirror the CASTs in database/03_views.sql.

[Keyless]
public class ProfitabilityItem
{
    public string ProductName { get; set; } = string.Empty;
    public string Segment { get; set; } = string.Empty;
    public int TotalUnitsSold { get; set; }
    public decimal NetRevenue { get; set; }
    public decimal NetProfit { get; set; }
    public decimal? ProfitMarginPercent { get; set; }   // NULL when NetRevenue = 0 (NULLIF)
    public string FinancialStatus { get; set; } = string.Empty;
}

[Keyless]
public class OverdueItem
{
    public string CompanyName { get; set; } = string.Empty;
    public string Segment { get; set; } = string.Empty;
    public string Industry { get; set; } = string.Empty;
    public int OverdueInvoiceCount { get; set; }
    public decimal TotalOverdueAmount { get; set; }
    public int MaxDaysOverdue { get; set; }
}

[Keyless]
public class ChurnItem
{
    public string CompanyName { get; set; } = string.Empty;
    public string Segment { get; set; } = string.Empty;
    public DateTime? LastOrderDate { get; set; }        // NULL for customers with no invoices (LEFT JOIN)
    public int? DaysSinceLastOrder { get; set; }
    public int TotalOrders { get; set; }
    public decimal TotalRevenueGenerated { get; set; }
    public string CustomerHealth { get; set; } = string.Empty;
}

public class DashboardViewModel
{
    public List<ProfitabilityItem> Profitability { get; set; } = new();
    public List<OverdueItem> OverdueReceivables { get; set; } = new();
    public List<ChurnItem> ChurnRisks { get; set; } = new();
    public string? AiExecutiveSummary { get; set; }     // null when no LLM API key is configured

    // ---- KPIs: derived from the lists above, so the numbers can never disagree with the tables.
    // Revenue is accrual-based (all invoices issued), not cash collected.
    public decimal TotalNetRevenue => Profitability.Sum(p => p.NetRevenue);
    public decimal TotalNetProfit => Profitability.Sum(p => p.NetProfit);
    public decimal? OverallMarginPercent =>
        TotalNetRevenue == 0 ? null : Math.Round(TotalNetProfit * 100 / TotalNetRevenue, 2);
    public decimal TotalOverdueAmount => OverdueReceivables.Sum(o => o.TotalOverdueAmount);
    public decimal OverdueShareOfRevenuePercent =>
        TotalNetRevenue == 0 ? 0 : Math.Round(TotalOverdueAmount * 100 / TotalNetRevenue, 2);
    public int AtRiskCustomerCount => ChurnRisks.Count(c => c.CustomerHealth != "AKTIF");
    public decimal AtRiskRevenue =>
        ChurnRisks.Where(c => c.CustomerHealth != "AKTIF").Sum(c => c.TotalRevenueGenerated);
    public decimal LossFromCriticalProducts =>
        Profitability.Where(p => p.FinancialStatus == "KRITIK ZARAR").Sum(p => p.NetProfit);
}
