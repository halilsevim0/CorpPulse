using CorpPulseWeb.Data;
using CorpPulseWeb.Models;
using CorpPulseWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Controllers;

public class DashboardController : Controller
{
    private readonly CorpPulseContext _db;
    private readonly IExecutiveSummaryService _summary;

    public DashboardController(CorpPulseContext db, IExecutiveSummaryService summary)
    {
        _db = db;
        _summary = summary;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        // AsNoTracking: read-only dashboard, so EF doesn't need to build change-tracking snapshots.
        // The queries run one after another: a single DbContext does not support parallel queries.
        var profitability = await _db.Profitability.AsNoTracking().ToListAsync(ct);
        var overdue = await _db.OverdueReceivables.AsNoTracking().ToListAsync(ct);
        var churn = await _db.ChurnRisks.AsNoTracking().ToListAsync(ct);

        // Sorting happens here, not in the views: SQL Server ignores/forbids ORDER BY in a view
        // (without TOP), so a view's row order is never guaranteed.
        var model = new DashboardViewModel
        {
            // Worst margin first. A NULL margin (zero revenue) has nothing to say, so it goes last.
            Profitability = profitability
                .OrderBy(p => p.ProfitMarginPercent ?? decimal.MaxValue)
                .ToList(),

            // Biggest cash exposure first, tie-break on how long it has been waiting.
            OverdueReceivables = overdue
                .OrderByDescending(o => o.TotalOverdueAmount)
                .ThenByDescending(o => o.MaxDaysOverdue)
                .ToList(),

            // Longest silence first. NULL = never ordered = highest risk, so it goes on top.
            ChurnRisks = churn
                .OrderByDescending(c => c.DaysSinceLastOrder ?? int.MaxValue)
                .ToList(),

        };

        // Built from the finished model, so the AI sees exactly the numbers the page shows.
        // Returns null (never throws) when no key is configured or the API call fails.
        model.AiExecutiveSummary = await _summary.GenerateAsync(model, ct);

        return View(model);
    }
}
