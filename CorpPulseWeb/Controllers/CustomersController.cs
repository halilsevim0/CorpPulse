using CorpPulseWeb.Data;
using CorpPulseWeb.Models;
using CorpPulseWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Controllers;

public class CustomersController : Controller
{
    private readonly CorpPulseContext _db;
    private readonly IExcelSync _excel;

    public CustomersController(CorpPulseContext db, IExcelSync excel)
    {
        _db = db;
        _excel = excel;
    }

    public async Task<IActionResult> Index(string? q, CancellationToken ct)
    {
        var query = _db.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(c => c.CompanyName.Contains(q) || c.Industry.Contains(q));

        ViewBag.Query = q;
        var list = await query.OrderByDescending(c => c.IsActive).ThenBy(c => c.CompanyName).ToListAsync(ct);
        return View(list);
    }

    public IActionResult Create() => View("Form", new CustomerForm());

    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var c = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.CustomerId == id, ct);
        if (c is null) return NotFound();
        return View("Form", new CustomerForm
        {
            CustomerId = c.CustomerId, CompanyName = c.CompanyName, Segment = c.Segment,
            Industry = c.Industry, IsActive = c.IsActive
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(CustomerForm form, CancellationToken ct)
    {
        form.CompanyName = form.CompanyName?.Trim() ?? string.Empty;
        form.Industry = form.Industry?.Trim() ?? string.Empty;

        // The analysis joins on company name in places (05_management_analysis.sql, step 5),
        // so names must stay unique. The database does not enforce it; this screen does.
        if (await _db.Customers.AnyAsync(c => c.CompanyName == form.CompanyName && c.CustomerId != form.CustomerId, ct))
            ModelState.AddModelError(nameof(form.CompanyName), "Bu isimde bir müşteri zaten var.");

        if (!ModelState.IsValid) return View("Form", form);

        Customer entity;
        if (form.CustomerId is int id)
        {
            entity = await _db.Customers.FirstOrDefaultAsync(c => c.CustomerId == id, ct) ?? throw new KeyNotFoundException();
        }
        else
        {
            entity = new Customer { CreatedDate = DateTime.Today };
            _db.Customers.Add(entity);
        }

        entity.CompanyName = form.CompanyName;
        entity.Segment = form.Segment;
        entity.Industry = form.Industry;
        entity.IsActive = form.IsActive;
        await _db.SaveChangesAsync(ct);

        // Customer name/segment also appears in the invoice and payment files.
        _excel.Request(ExcelBook.Customers, ExcelBook.Invoices, ExcelBook.Payments);

        TempData["Message"] = form.CustomerId is null
            ? $"Müşteri eklendi: {entity.CompanyName}"
            : $"Müşteri güncellendi: {entity.CompanyName}";
        return RedirectToAction(nameof(Index));
    }
}
