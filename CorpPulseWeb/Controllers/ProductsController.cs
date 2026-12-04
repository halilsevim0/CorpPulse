using CorpPulseWeb.Data;
using CorpPulseWeb.Models;
using CorpPulseWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Controllers;

public class ProductsController : Controller
{
    private readonly CorpPulseContext _db;
    private readonly IExcelSync _excel;

    public ProductsController(CorpPulseContext db, IExcelSync excel)
    {
        _db = db;
        _excel = excel;
    }

    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(await _db.Products.AsNoTracking().OrderBy(p => p.ProductName).ToListAsync(ct));

    public IActionResult Create() => View("Form", new ProductForm());

    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var p = await _db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.ProductId == id, ct);
        if (p is null) return NotFound();
        return View("Form", new ProductForm
        {
            ProductId = p.ProductId, ProductName = p.ProductName, Category = p.Category,
            UnitCost = p.UnitCost, ListPrice = p.ListPrice
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(ProductForm form, CancellationToken ct)
    {
        form.ProductName = form.ProductName?.Trim() ?? string.Empty;
        form.Category = form.Category?.Trim() ?? string.Empty;

        if (await _db.Products.AnyAsync(p => p.ProductName == form.ProductName && p.ProductId != form.ProductId, ct))
            ModelState.AddModelError(nameof(form.ProductName), "Bu isimde bir ürün zaten var.");

        if (!ModelState.IsValid) return View("Form", form);

        Product entity;
        if (form.ProductId is int id)
        {
            entity = await _db.Products.FirstOrDefaultAsync(p => p.ProductId == id, ct) ?? throw new KeyNotFoundException();
        }
        else
        {
            entity = new Product();
            _db.Products.Add(entity);
        }

        // Changing UnitCost here does NOT rewrite history: past invoice lines keep their own
        // UnitCostAtSale snapshot, so last year's profit stays what it really was.
        entity.ProductName = form.ProductName;
        entity.Category = form.Category;
        entity.UnitCost = Math.Round(form.UnitCost!.Value, 2);
        entity.ListPrice = Math.Round(form.ListPrice!.Value, 2);
        await _db.SaveChangesAsync(ct);

        _excel.Request(ExcelBook.Products, ExcelBook.Invoices);   // product names appear on invoice lines

        TempData["Message"] = form.ProductId is null
            ? $"Ürün eklendi: {entity.ProductName}"
            : $"Ürün güncellendi: {entity.ProductName}";
        if (entity.ListPrice < entity.UnitCost)
            TempData["Warning"] = "Dikkat: liste fiyatı maliyetin altında; bu ürün indirimsiz de zararına satılır.";
        return RedirectToAction(nameof(Index));
    }
}
