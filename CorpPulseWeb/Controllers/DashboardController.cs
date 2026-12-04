using CorpPulseWeb.Data;
using CorpPulseWeb.Models;
using CorpPulseWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Controllers;

public class DashboardController : Controller
{
    // Same fixed reference date the SQL views use (database/03_views.sql).
    private static readonly DateOnly ReferenceDate = new(2026, 12, 1);

    private readonly CorpPulseContext _db;
    private readonly IExecutiveSummaryService _summary;
    private readonly IDashboardExcelExporter _excel;

    public DashboardController(CorpPulseContext db, IExecutiveSummaryService summary, IDashboardExcelExporter excel)
    {
        _db = db;
        _summary = summary;
        _excel = excel;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var model = await BuildModelAsync(ct);

        // Built from the finished model, so the AI sees exactly the numbers the page shows.
        // Returns null (never throws) when no key is configured or the API call fails.
        model.AiExecutiveSummary = await _summary.GenerateAsync(model, ct);

        return View(model);
    }

    // GET /Dashboard/Export -> .xlsx with the same lists, in the same order, as the page.
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var model = await BuildModelAsync(ct);
        // The summary is cached by input hash, so this is normally a cache hit, not a new API call.
        model.AiExecutiveSummary = await _summary.GenerateAsync(model, ct);

        var bytes = _excel.Export(model, ReferenceDate);
        var fileName = $"CorpPulse_Dashboard_{ReferenceDate:yyyyMMdd}.xlsx";
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    // One place that reads and sorts the views, so the page and the export can never disagree.
    private async Task<DashboardViewModel> BuildModelAsync(CancellationToken ct)
    {
        // AsNoTracking: read-only dashboard, so EF doesn't need to build change-tracking snapshots.
        // The queries run one after another: a single DbContext does not support parallel queries.
        var profitability = await _db.Profitability.AsNoTracking().ToListAsync(ct);
        var overdue = await _db.OverdueReceivables.AsNoTracking().ToListAsync(ct);
        var churn = await _db.ChurnRisks.AsNoTracking().ToListAsync(ct);

        // Sorting happens here, not in the views: SQL Server ignores/forbids ORDER BY in a view
        // (without TOP), so a view's row order is never guaranteed.
        return new DashboardViewModel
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
    }
}
