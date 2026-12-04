using System.Collections.Concurrent;
using System.Threading.Channels;
using ClosedXML.Excel;
using CorpPulseWeb.Data;
using CorpPulseWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Services;

/*
 * Keeps one Excel file per data-entry screen in step with the database.
 *
 * Design: the DATABASE is the system of record; the Excel files are copies.
 *   1. A controller saves to SQL Server (transactional, constraint-checked).
 *   2. It then calls IExcelSync.Request(...) - this only drops a message in a queue
 *      and returns at once, so the user never waits for Excel.
 *   3. A background worker rebuilds the requested workbooks from the database and
 *      replaces the files (write to a temp file, then swap).
 * Why not write each entry straight into the .xlsx? If someone has the file open in
 * Excel it is locked: a direct write would fail and the entry would be lost, and two
 * users saving at the same moment would overwrite each other. Rebuilding from the
 * database is idempotent: if a write fails, the next attempt still produces the full,
 * correct file.
 */

public enum ExcelBook { Customers, Products, Invoices, Payments }

public record ExcelBookState(DateTime? LastWrittenAt, string? LastError, bool Pending);

public interface IExcelSync
{
    void Request(params ExcelBook[] books);
    ExcelBookState GetState(ExcelBook book);
    string GetPath(ExcelBook book);
    string FileName(ExcelBook book);
}

public class ExcelSyncOptions
{
    public const string SectionName = "ExcelSync";
    // Relative paths are resolved against the web project's content root.
    public string Folder { get; set; } = "../reports/live";
    public int RetrySeconds { get; set; } = 15;
}

public class ExcelSync : IExcelSync
{
    private readonly Channel<ExcelBook> _queue = Channel.CreateUnbounded<ExcelBook>();
    private readonly ConcurrentDictionary<ExcelBook, ExcelBookState> _state = new();
    private readonly string _folder;

    public ExcelSync(Microsoft.Extensions.Options.IOptions<ExcelSyncOptions> options, IWebHostEnvironment env)
    {
        _folder = Path.GetFullPath(Path.Combine(env.ContentRootPath, options.Value.Folder));
        Directory.CreateDirectory(_folder);
    }

    internal ChannelReader<ExcelBook> Reader => _queue.Reader;

    public void Request(params ExcelBook[] books)
    {
        foreach (var b in books)
        {
            _state.AddOrUpdate(b, new ExcelBookState(null, null, true), (_, s) => s with { Pending = true });
            _queue.Writer.TryWrite(b);
        }
    }

    public ExcelBookState GetState(ExcelBook book) =>
        _state.TryGetValue(book, out var s) ? s : new ExcelBookState(null, null, false);

    public string FileName(ExcelBook book) => book switch
    {
        ExcelBook.Customers => "Musteriler.xlsx",
        ExcelBook.Products => "Urunler.xlsx",
        ExcelBook.Invoices => "Faturalar.xlsx",
        ExcelBook.Payments => "Tahsilatlar.xlsx",
        _ => throw new ArgumentOutOfRangeException(nameof(book))
    };

    public string GetPath(ExcelBook book) => Path.Combine(_folder, FileName(book));

    internal void MarkWritten(ExcelBook b) =>
        _state[b] = new ExcelBookState(DateTime.Now, null, false);

    internal void MarkFailed(ExcelBook b, string error) =>
        _state.AddOrUpdate(b, new ExcelBookState(null, error, true),
            (_, s) => s with { LastError = error, Pending = true });
}

public class ExcelSyncWorker : BackgroundService
{
    private readonly ExcelSync _sync;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ExcelSyncWorker> _log;
    private readonly TimeSpan _retry;

    public ExcelSyncWorker(IExcelSync sync, IServiceScopeFactory scopes, ILogger<ExcelSyncWorker> log,
        Microsoft.Extensions.Options.IOptions<ExcelSyncOptions> options)
    {
        _sync = (ExcelSync)sync;
        _scopes = scopes;
        _log = log;
        _retry = TimeSpan.FromSeconds(Math.Max(1, options.Value.RetrySeconds));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // On start-up, build every file once so they always exist and match the database.
        _sync.Request(Enum.GetValues<ExcelBook>());

        while (await _sync.Reader.WaitToReadAsync(stoppingToken))
        {
            // Short debounce: five lines saved in a row become one rebuild, not five.
            await Task.Delay(300, stoppingToken);
            var batch = new HashSet<ExcelBook>();
            while (_sync.Reader.TryRead(out var b)) batch.Add(b);

            foreach (var book in batch)
            {
                try
                {
                    await WriteAsync(book, stoppingToken);
                    _sync.MarkWritten(book);
                }
                // A file open in Excel surfaces as IOException (sharing violation) or, when the
                // target is replaced, as UnauthorizedAccessException ("Access to the path is denied").
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Typical cause: the file is open in Excel. Nothing is lost - the data is in SQL -
                    // so we simply try again later.
                    _log.LogWarning("Excel {File} could not be written ({Message}); retrying in {Sec}s",
                        _sync.FileName(book), ex.Message, _retry.TotalSeconds);
                    _sync.MarkFailed(book, "Dosya şu an açık veya kilitli; kapatıldığında otomatik güncellenecek.");
                    _ = RetryLaterAsync(book, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogError(ex, "Excel {File} could not be built", _sync.FileName(book));
                    _sync.MarkFailed(book, "Excel dosyası oluşturulamadı: " + ex.Message);
                    _ = RetryLaterAsync(book, stoppingToken);
                }
            }
        }
    }

    private async Task RetryLaterAsync(ExcelBook book, CancellationToken ct)
    {
        try
        {
            await Task.Delay(_retry, ct);
            _sync.Request(book);
        }
        catch (OperationCanceledException) { }
    }

    private async Task WriteAsync(ExcelBook book, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CorpPulseContext>();

        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial";
        wb.Style.Font.FontSize = 10;

        switch (book)
        {
            case ExcelBook.Customers: await BuildCustomers(wb, db, ct); break;
            case ExcelBook.Products: await BuildProducts(wb, db, ct); break;
            case ExcelBook.Invoices: await BuildInvoices(wb, db, ct); break;
            case ExcelBook.Payments: await BuildPayments(wb, db, ct); break;
        }

        // Write to a temp file in the same folder, then swap: a reader never sees a half-written file.
        var target = _sync.GetPath(book);
        var temp = target + ".tmp";
        using (var ms = new MemoryStream())
        {
            wb.SaveAs(ms);                                   // ClosedXML only accepts .xlsx-style file names
            await File.WriteAllBytesAsync(temp, ms.ToArray(), ct);
        }
        File.Move(temp, target, overwrite: true);   // throws IOException if Excel holds the file open
    }

    // ------------------------------------------------------------------ workbooks
    private const string Money = "#,##0.00 \"₺\";-#,##0.00 \"₺\"";
    private const string Pct = "0.0%";
    private const string Date = "yyyy-mm-dd";

    private static async Task BuildCustomers(XLWorkbook wb, CorpPulseContext db, CancellationToken ct)
    {
        var rows = await db.Customers.AsNoTracking()
            .OrderBy(c => c.CustomerId)
            .Select(c => new
            {
                c.CustomerId, c.CompanyName, c.Segment, c.Industry, c.CreatedDate, c.IsActive,
                Invoices = c.Invoices.Count,
                LastInvoice = c.Invoices.Max(i => (DateTime?)i.InvoiceDate),
                Revenue = c.Invoices.SelectMany(i => i.Details)
                    .Sum(d => (decimal?)(d.Quantity * d.UnitPrice * (1 - d.DiscountRate))) ?? 0
            })
            .ToListAsync(ct);

        Table(wb.AddWorksheet("Müşteriler"), "Müşteriler",
            ["Müşteri No", "Firma", "Segment", "Sektör", "Kayıt Tarihi", "Durum", "Fatura Sayısı",
             "Son Fatura", "Toplam Net Ciro (₺)"],
            rows.Select(r => new object?[]
            {
                r.CustomerId, r.CompanyName, r.Segment, r.Industry, r.CreatedDate,
                r.IsActive ? "Aktif" : "Pasif", r.Invoices, r.LastInvoice, r.Revenue
            }),
            new() { [5] = Date, [8] = Date, [9] = Money });
    }

    private static async Task BuildProducts(XLWorkbook wb, CorpPulseContext db, CancellationToken ct)
    {
        var rows = await db.Products.AsNoTracking().OrderBy(p => p.ProductId).ToListAsync(ct);
        Table(wb.AddWorksheet("Ürünler"), "Ürünler",
            // List margin is also the largest discount that does not lose money on this product.
            ["Ürün No", "Ürün", "Kategori", "Birim Maliyet (₺)", "Liste Fiyatı (₺)",
             "Liste Marjı (= zararsız en yüksek indirim)"],
            rows.Select(p => new object?[]
            {
                p.ProductId, p.ProductName, p.Category, p.UnitCost, p.ListPrice,
                p.ListPrice == 0 ? null : (p.ListPrice - p.UnitCost) / p.ListPrice
            }),
            new() { [4] = Money, [5] = Money, [6] = Pct });
    }

    private static async Task BuildInvoices(XLWorkbook wb, CorpPulseContext db, CancellationToken ct)
    {
        var invoices = await db.Invoices.AsNoTracking()
            .Include(i => i.Customer)
            .Include(i => i.Details).ThenInclude(d => d.Product)
            .OrderByDescending(i => i.InvoiceId)
            .ToListAsync(ct);

        Table(wb.AddWorksheet("Faturalar"), "Faturalar (en yeni üstte)",
            ["Fatura No", "Fatura Tarihi", "Müşteri", "Segment", "Vade Tarihi", "Durum", "Ödeme Tarihi",
             "Satır", "Net Tutar (₺)", "Net Kâr (₺)", "Marj"],
            invoices.Select(i =>
            {
                var net = i.Details.Sum(d => d.NetRevenue);
                var profit = i.Details.Sum(d => d.NetProfit);
                return new object?[]
                {
                    i.InvoiceId, i.InvoiceDate, i.Customer?.CompanyName, i.Customer?.Segment, i.DueDate,
                    InvoiceStatuses.Label(i.Status), i.PaidDate, i.Details.Count, net, profit,
                    net == 0 ? null : profit / net
                };
            }),
            new() { [2] = Date, [5] = Date, [7] = Date, [9] = Money, [10] = Money, [11] = Pct });

        Table(wb.AddWorksheet("Fatura Satırları"), "Fatura satırları",
            ["Satır No", "Fatura No", "Fatura Tarihi", "Müşteri", "Ürün", "Miktar", "Birim Fiyat (₺)",
             "İndirim", "Satış Anı Maliyeti (₺)", "Net Ciro (₺)", "Net Kâr (₺)", "Zararlı mı?"],
            invoices.SelectMany(i => i.Details.OrderBy(d => d.DetailId).Select(d => new object?[]
            {
                d.DetailId, i.InvoiceId, i.InvoiceDate, i.Customer?.CompanyName, d.Product?.ProductName,
                d.Quantity, d.UnitPrice, d.DiscountRate, d.UnitCostAtSale, d.NetRevenue, d.NetProfit,
                d.NetProfit < 0 ? "EVET" : "hayır"
            })),
            new() { [3] = Date, [7] = Money, [8] = Pct, [9] = Money, [10] = Money, [11] = Money });
    }

    private static async Task BuildPayments(XLWorkbook wb, CorpPulseContext db, CancellationToken ct)
    {
        var invoices = await db.Invoices.AsNoTracking()
            .Include(i => i.Customer)
            .Include(i => i.Details)
            .ToListAsync(ct);
        var today = DateTime.Today;

        Table(wb.AddWorksheet("Açık Alacaklar"), "Açık alacaklar (ödenmemiş faturalar, en eski vade üstte)",
            ["Fatura No", "Müşteri", "Segment", "Fatura Tarihi", "Vade Tarihi", "Durum", "Tutar (₺)",
             "Vadeden Bu Yana (gün)"],
            invoices.Where(i => i.Status != InvoiceStatuses.Paid).OrderBy(i => i.DueDate).Select(i => new object?[]
            {
                i.InvoiceId, i.Customer?.CompanyName, i.Customer?.Segment, i.InvoiceDate, i.DueDate,
                InvoiceStatuses.Label(i.Status), i.NetAmount, Math.Max(0, (today - i.DueDate).Days)
            }),
            new() { [4] = Date, [5] = Date, [7] = Money });

        Table(wb.AddWorksheet("Tahsilatlar"), "Tahsil edilen faturalar (en yeni ödeme üstte)",
            ["Fatura No", "Müşteri", "Segment", "Fatura Tarihi", "Vade Tarihi", "Ödeme Tarihi", "Tutar (₺)",
             "Tahsilat Süresi (gün)", "Vadeye Göre (gün)"],
            invoices.Where(i => i.Status == InvoiceStatuses.Paid)
                .OrderByDescending(i => i.PaidDate).ThenByDescending(i => i.InvoiceId)
                .Select(i => new object?[]
                {
                    i.InvoiceId, i.Customer?.CompanyName, i.Customer?.Segment, i.InvoiceDate, i.DueDate,
                    i.PaidDate, i.NetAmount,
                    (i.PaidDate!.Value - i.InvoiceDate).Days,
                    (i.PaidDate!.Value - i.DueDate).Days          // > 0 = paid late
                }),
            new() { [4] = Date, [5] = Date, [6] = Date, [7] = Money });
    }

    private static void Table(IXLWorksheet ws, string title, string[] headers, IEnumerable<object?[]> rows,
        Dictionary<int, string> formats)
    {
        ws.Cell(1, 1).Value = title;
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(12);
        ws.Cell(2, 1).Value = $"CorpPulseDB'den otomatik üretildi: {DateTime.Now:yyyy-MM-dd HH:mm:ss}. " +
                              "Bu dosyayı düzenlemeyin; değişiklikleri uygulamadan yapın.";
        ws.Cell(2, 1).Style.Font.SetItalic().Font.SetFontColor(XLColor.Gray);

        const int head = 4;
        for (int c = 0; c < headers.Length; c++) ws.Cell(head, c + 1).Value = headers[c];

        int r = head;
        foreach (var row in rows)
        {
            r++;
            for (int c = 0; c < row.Length; c++) ws.Cell(r, c + 1).Value = XLCellValue.FromObject(row[c]);
        }

        var range = ws.Range(head, 1, Math.Max(r, head + 1), headers.Length);
        foreach (var (col, fmt) in formats)
            ws.Range(head + 1, col, Math.Max(r, head + 1), col).Style.NumberFormat.Format = fmt;
        range.CreateTable().Theme = XLTableTheme.TableStyleMedium2;
        ws.SheetView.FreezeRows(head);
        ws.Columns(1, headers.Length).AdjustToContents(head, Math.Min(r, head + 300));
        foreach (var col in ws.Columns(1, headers.Length))
            col.Width = Math.Min(Math.Max(col.Width, 10), 42);
    }
}
