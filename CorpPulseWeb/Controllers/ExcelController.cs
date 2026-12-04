using CorpPulseWeb.Services;
using Microsoft.AspNetCore.Mvc;

namespace CorpPulseWeb.Controllers;

// Serves the live Excel copies kept up to date by ExcelSyncWorker.
public class ExcelController : Controller
{
    private readonly IExcelSync _sync;
    public ExcelController(IExcelSync sync) => _sync = sync;

    // GET /Excel/Download?book=Invoices
    public IActionResult Download(ExcelBook book)
    {
        var path = _sync.GetPath(book);
        if (!System.IO.File.Exists(path))
            return NotFound("Excel dosyası henüz oluşturulmadı. Birkaç saniye sonra tekrar deneyin.");

        // FileShare.ReadWrite: reading must not block the worker from replacing the file.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _sync.FileName(book));
    }
}
