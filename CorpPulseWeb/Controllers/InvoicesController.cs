using CorpPulseWeb.Data;
using CorpPulseWeb.Models;
using CorpPulseWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Controllers;

public class InvoicesController : Controller
{
    private const int EmptyLines = 3;
    private readonly CorpPulseContext _db;
    private readonly IExcelSync _excel;

    public InvoicesController(CorpPulseContext db, IExcelSync excel)
    {
        _db = db;
        _excel = excel;
    }

    public async Task<IActionResult> Index(string? status, CancellationToken ct)
    {
        var query = _db.Invoices.AsNoTracking().Include(i => i.Customer).Include(i => i.Details).AsQueryable();
        if (!string.IsNullOrEmpty(status)) query = query.Where(i => i.Status == status);

        ViewBag.Status = status;
        ViewBag.Total = await query.CountAsync(ct);
        // Newest first; the full list is in the Excel file, the screen shows the latest 100.
        var list = await query.OrderByDescending(i => i.InvoiceId).Take(100).AsSplitQuery().ToListAsync(ct);
        return View(list);
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var inv = await _db.Invoices.AsNoTracking()
            .Include(i => i.Customer)
            .Include(i => i.Details).ThenInclude(d => d.Product)
            .FirstOrDefaultAsync(i => i.InvoiceId == id, ct);
        return inv is null ? NotFound() : View(inv);
    }

    public async Task<IActionResult> Create(int? customerId, CancellationToken ct)
    {
        var form = new InvoiceForm { CustomerId = customerId, InvoiceDate = DateTime.Today };
        await FillLookupsAsync(ct);
        PadLines(form);
        return View(form);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(InvoiceForm form, CancellationToken ct)
    {
        // Rows the user left completely empty are not errors, just ignore them.
        form.Lines = form.Lines.Where(l => !l.IsEmpty).ToList();

        var customer = form.CustomerId is int cid
            ? await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.CustomerId == cid, ct)
            : null;
        if (form.CustomerId is not null && customer is null)
            ModelState.AddModelError(nameof(form.CustomerId), "Müşteri bulunamadı.");
        else if (customer is { IsActive: false })
            ModelState.AddModelError(nameof(form.CustomerId), "Pasif müşteriye fatura kesilemez.");

        if (form.InvoiceDate is DateTime d && d.Date > DateTime.Today)
            ModelState.AddModelError(nameof(form.InvoiceDate), "Fatura tarihi bugünden ileri olamaz.");

        if (form.Lines.Count == 0)
            ModelState.AddModelError(string.Empty, "En az bir ürün satırı girin.");

        var productIds = form.Lines.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).Distinct().ToList();
        var products = await _db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId, ct);

        var lossLines = new List<string>();
        for (int i = 0; i < form.Lines.Count; i++)
        {
            var l = form.Lines[i];
            var n = i + 1;
            if (l.ProductId is null || !products.TryGetValue(l.ProductId.Value, out var p))
            {
                ModelState.AddModelError(string.Empty, $"Satır {n}: ürün seçin.");
                continue;
            }
            if (l.Quantity is null or <= 0)
                ModelState.AddModelError(string.Empty, $"Satır {n}: miktar 1 veya daha büyük olmalı.");
            if (l.UnitPrice is < 0)
                ModelState.AddModelError(string.Empty, $"Satır {n}: birim fiyat negatif olamaz.");
            if (l.DiscountPercent is < 0 or > 100)
                ModelState.AddModelError(string.Empty, $"Satır {n}: indirim %0 ile %100 arasında olmalı.");

            // Business rule (BR-05): a line whose net unit price is below cost is a loss-making sale.
            var price = l.UnitPrice ?? p.ListPrice;
            var net = price * (1 - (l.DiscountPercent ?? 0) / 100m);
            if (net < p.UnitCost)
                lossLines.Add($"Satır {n} ({p.ProductName}): net birim fiyat {net:N2} ₺, maliyet {p.UnitCost:N2} ₺");
        }

        // Loss-making lines are allowed (sometimes on purpose), but never by accident:
        // the user must tick an explicit confirmation. This is the control the analysis recommends.
        if (ModelState.IsValid && lossLines.Count > 0 && !form.ConfirmLoss)
        {
            ViewBag.LossLines = lossLines;
            ModelState.AddModelError(nameof(form.ConfirmLoss),
                "Bazı satırlar maliyetin altında satılıyor. Bilerek yapıyorsanız onay kutusunu işaretleyin.");
        }

        if (!ModelState.IsValid)
        {
            await FillLookupsAsync(ct);
            PadLines(form);
            return View(form);
        }

        var invoiceDate = form.InvoiceDate!.Value.Date;
        var dueDate = invoiceDate.AddDays(Segments.PaymentTermDays(customer!.Segment));
        var invoice = new Invoice
        {
            CustomerId = customer.CustomerId,
            InvoiceDate = invoiceDate,
            DueDate = dueDate,
            // A back-dated invoice can already be past its due date.
            Status = dueDate < DateTime.Today ? InvoiceStatuses.Overdue : InvoiceStatuses.Pending,
            Details = form.Lines.Select(l =>
            {
                var p = products[l.ProductId!.Value];
                return new InvoiceDetail
                {
                    ProductId = p.ProductId,
                    Quantity = l.Quantity!.Value,
                    UnitPrice = Math.Round(l.UnitPrice ?? p.ListPrice, 2),
                    DiscountRate = Math.Round((l.DiscountPercent ?? 0) / 100m, 4),
                    UnitCostAtSale = p.UnitCost          // snapshot: later cost changes don't rewrite this sale
                };
            }).ToList()
        };

        // One SaveChanges = one transaction: the invoice and all its lines are saved together or not at all.
        _db.Invoices.Add(invoice);
        await _db.SaveChangesAsync(ct);

        _excel.Request(ExcelBook.Invoices, ExcelBook.Payments, ExcelBook.Customers);

        TempData["Message"] = $"Fatura #{invoice.InvoiceId} kaydedildi · vade {dueDate:dd.MM.yyyy}";
        if (lossLines.Count > 0)
            TempData["Warning"] = $"{lossLines.Count} satır maliyetin altında satıldı (onaylı).";
        return RedirectToAction(nameof(Details), new { id = invoice.InvoiceId });
    }

    private async Task FillLookupsAsync(CancellationToken ct)
    {
        ViewBag.Customers = await _db.Customers.AsNoTracking().Where(c => c.IsActive)
            .OrderBy(c => c.CompanyName)
            .Select(c => new CustomerOption(c.CustomerId, c.CompanyName, c.Segment)).ToListAsync(ct);
        ViewBag.Products = await _db.Products.AsNoTracking().OrderBy(p => p.ProductName)
            .Select(p => new ProductOption(p.ProductId, p.ProductName, p.ListPrice, p.UnitCost)).ToListAsync(ct);
    }

    private static void PadLines(InvoiceForm form)
    {
        while (form.Lines.Count < EmptyLines) form.Lines.Add(new InvoiceLineForm());
    }
}
