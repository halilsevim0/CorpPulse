using CorpPulseWeb.Data;
using CorpPulseWeb.Models;
using CorpPulseWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Controllers;

// Tahsilat: record payments and keep invoice status honest.
public class PaymentsController : Controller
{
    private readonly CorpPulseContext _db;
    private readonly IExcelSync _excel;

    public PaymentsController(CorpPulseContext db, IExcelSync excel)
    {
        _db = db;
        _excel = excel;
    }

    public async Task<IActionResult> Index(string? q, CancellationToken ct)
    {
        var open = _db.Invoices.AsNoTracking()
            .Include(i => i.Customer).Include(i => i.Details)
            .Where(i => i.Status != InvoiceStatuses.Paid);
        if (!string.IsNullOrWhiteSpace(q))
            open = open.Where(i => i.Customer!.CompanyName.Contains(q) || i.InvoiceId.ToString() == q);

        ViewBag.Query = q;
        ViewBag.Open = await open.OrderBy(i => i.DueDate).AsSplitQuery().ToListAsync(ct);
        ViewBag.RecentPaid = await _db.Invoices.AsNoTracking()
            .Include(i => i.Customer).Include(i => i.Details)
            .Where(i => i.Status == InvoiceStatuses.Paid)
            .OrderByDescending(i => i.PaidDate).ThenByDescending(i => i.InvoiceId)
            .Take(15).AsSplitQuery().ToListAsync(ct);

        // Data-quality check DQ-01 (FRD): unpaid invoices past due but still marked Pending.
        var today = DateTime.Today;
        ViewBag.StalePending = await _db.Invoices.CountAsync(
            i => i.Status == InvoiceStatuses.Pending && i.DueDate < today, ct);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Pay(PaymentForm form, CancellationToken ct)
    {
        var inv = await _db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.InvoiceId == form.InvoiceId, ct);
        if (inv is null) return NotFound();

        var paid = form.PaidDate?.Date;
        string? error = paid switch
        {
            null => "Ödeme tarihi girin.",
            _ when paid < inv.InvoiceDate => "Ödeme tarihi fatura tarihinden önce olamaz.",
            _ when paid > DateTime.Today => "Ödeme tarihi bugünden ileri olamaz.",
            _ => null
        };
        if (error is not null)
        {
            TempData["Warning"] = $"Fatura #{inv.InvoiceId}: {error}";
            return RedirectToAction(nameof(Index));
        }

        // Atomic "only if still unpaid": if two people record the same payment at the same time,
        // exactly one update succeeds and the other is told it was already paid.
        // Status and PaidDate change together, as CK_Invoices_PaidConsistency requires.
        var updated = await _db.Invoices
            .Where(i => i.InvoiceId == inv.InvoiceId && i.Status != InvoiceStatuses.Paid)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, InvoiceStatuses.Paid)
                .SetProperty(i => i.PaidDate, paid), ct);

        if (updated == 0)
        {
            TempData["Warning"] = $"Fatura #{inv.InvoiceId} zaten ödenmiş görünüyor.";
            return RedirectToAction(nameof(Index));
        }

        _excel.Request(ExcelBook.Payments, ExcelBook.Invoices);
        var late = (paid!.Value - inv.DueDate).Days;
        TempData["Message"] = $"Fatura #{inv.InvoiceId} tahsil edildi ({paid:dd.MM.yyyy})" +
                              (late > 0 ? $" · vadeden {late} gün sonra" : " · vadesinde");
        return RedirectToAction(nameof(Index));
    }

    // Moves unpaid invoices whose due date has passed from Pending to Overdue (BR-08).
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RefreshOverdue(CancellationToken ct)
    {
        var today = DateTime.Today;
        var n = await _db.Invoices
            .Where(i => i.Status == InvoiceStatuses.Pending && i.DueDate < today)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, InvoiceStatuses.Overdue), ct);

        if (n > 0) _excel.Request(ExcelBook.Payments, ExcelBook.Invoices);
        TempData["Message"] = n == 0
            ? "Vadesi geçip hâlâ 'vadesi gelmedi' görünen fatura yok."
            : $"{n} fatura 'vadesi geçti' durumuna alındı.";
        return RedirectToAction(nameof(Index));
    }
}
