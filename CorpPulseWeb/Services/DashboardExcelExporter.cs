using ClosedXML.Excel;
using CorpPulseWeb.Models;

namespace CorpPulseWeb.Services;

/// <summary>
/// Writes exactly what the dashboard shows (same view model, same sort order) to an .xlsx.
/// This is a data export for the user to filter and pivot; the formula-driven
/// management workbook is reports/CorpPulse_Analysis.xlsx (scripts/export_analysis_xlsx.py).
/// </summary>
public interface IDashboardExcelExporter
{
    byte[] Export(DashboardViewModel model, DateOnly referenceDate);
}

public class DashboardExcelExporter : IDashboardExcelExporter
{
    private const string Money = "#,##0 \"₺\";-#,##0 \"₺\"";
    private const string Percent = "0.0%";
    private const string Integer = "#,##0";

    public byte[] Export(DashboardViewModel model, DateOnly referenceDate)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial";
        wb.Style.Font.FontSize = 10;

        WriteSummary(wb.AddWorksheet("Özet"), model, referenceDate);

        // Percentages: the views return 46.23 (percent units); Excel expects 0.4623 for a % format.
        WriteTable(wb.AddWorksheet("Kârlılık"), "Ürün × segment kârlılık (vw_ProfitabilityAnalysis)",
            ["Ürün", "Segment", "Satılan Adet", "Net Ciro (₺)", "Net Kâr (₺)", "Kâr Marjı", "Durum"],
            model.Profitability.Select(p => new object?[]
            {
                p.ProductName, p.Segment, p.TotalUnitsSold, p.NetRevenue, p.NetProfit,
                p.ProfitMarginPercent / 100m, p.FinancialStatus
            }),
            new() { [3] = Integer, [4] = Money, [5] = Money, [6] = Percent },
            statusColumn: 7);

        WriteTable(wb.AddWorksheet("Gecikmiş Alacak"), "Vadesi geçmiş alacaklar (vw_OverdueReceivables)",
            ["Müşteri", "Segment", "Sektör", "Gecikmiş Fatura", "Gecikmiş Tutar (₺)", "En Uzun Gecikme (gün)"],
            model.OverdueReceivables.Select(o => new object?[]
            {
                o.CompanyName, o.Segment, o.Industry, o.OverdueInvoiceCount, o.TotalOverdueAmount, o.MaxDaysOverdue
            }),
            new() { [4] = Integer, [5] = Money, [6] = Integer });

        WriteTable(wb.AddWorksheet("Müşteri Kaybı"), "Müşteri kayıp riski (vw_CustomerChurnRisk)",
            ["Müşteri", "Segment", "Son Sipariş", "Son Siparişten Beri (gün)", "Sipariş Sayısı",
             "Toplam Ciro (₺)", "Müşteri Durumu"],
            model.ChurnRisks.Select(c => new object?[]
            {
                c.CompanyName, c.Segment, c.LastOrderDate, c.DaysSinceLastOrder, c.TotalOrders,
                c.TotalRevenueGenerated, c.CustomerHealth
            }),
            new() { [3] = "yyyy-mm-dd", [4] = Integer, [5] = Integer, [6] = Money },
            statusColumn: 7);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteSummary(IXLWorksheet ws, DashboardViewModel m, DateOnly referenceDate)
    {
        ws.Cell("A1").Value = "NovaTech Bilişim A.Ş. — Finansal Sağlık Paneli";
        ws.Cell("A1").Style.Font.SetBold().Font.SetFontSize(14);
        ws.Cell("A2").Value = $"Referans tarihi: {referenceDate:yyyy-MM-dd} · Dışa aktarma: {DateTime.Now:yyyy-MM-dd HH:mm}";
        ws.Cell("A2").Style.Font.SetItalic().Font.SetFontColor(XLColor.Gray);

        var rows = new (string Label, object Value, string Format)[]
        {
            ("Toplam net ciro (₺)", m.TotalNetRevenue, Money),
            ("Toplam net kâr (₺)", m.TotalNetProfit, Money),
            ("Genel net kâr marjı", (m.OverallMarginPercent ?? 0) / 100m, Percent),
            ("Kritik ürünlerden zarar (₺)", m.LossFromCriticalProducts, Money),
            ("Toplam gecikmiş alacak (₺)", m.TotalOverdueAmount, Money),
            ("Gecikmiş alacak / ciro", m.OverdueShareOfRevenuePercent / 100m, Percent),
            ("Gecikmiş borcu olan müşteri", m.OverdueReceivables.Count, Integer),
            ("Kayıp riskindeki müşteri", m.AtRiskCustomerCount, Integer),
            ("Bu müşterilerin yıllık cirosu (₺)", m.AtRiskRevenue, Money),
        };

        Header(ws.Range("A4:B4"), ["Gösterge", "Değer"]);
        for (int i = 0; i < rows.Length; i++)
        {
            var r = 5 + i;
            ws.Cell(r, 1).Value = rows[i].Label;
            ws.Cell(r, 2).Value = XLCellValue.FromObject(rows[i].Value);
            ws.Cell(r, 2).Style.NumberFormat.Format = rows[i].Format;
        }
        ws.Range(4, 1, 4 + rows.Length, 2).Style.Border.SetOutsideBorder(XLBorderStyleValues.Thin)
            .Border.SetInsideBorder(XLBorderStyleValues.Thin);

        if (!string.IsNullOrWhiteSpace(m.AiExecutiveSummary))
        {
            var r = 6 + rows.Length;
            ws.Cell(r, 1).Value = "Yönetici özeti (AI)";
            ws.Cell(r, 1).Style.Font.SetBold();
            ws.Range(r + 1, 1, r + 1, 2).Merge().Value = m.AiExecutiveSummary;
            ws.Range(r + 1, 1, r + 1, 2).Style.Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Top);
            ws.Row(r + 1).Height = 90;
        }

        ws.Column(1).Width = 38;
        ws.Column(2).Width = 22;
    }

    private static void WriteTable(IXLWorksheet ws, string title, string[] headers,
        IEnumerable<object?[]> rows, Dictionary<int, string> formats, int? statusColumn = null)
    {
        ws.Cell("A1").Value = title;
        ws.Cell("A1").Style.Font.SetBold().Font.SetFontSize(12);

        const int headerRow = 3;
        Header(ws.Range(headerRow, 1, headerRow, headers.Length), headers);

        int r = headerRow;
        foreach (var row in rows)
        {
            r++;
            for (int c = 0; c < row.Length; c++)
                ws.Cell(r, c + 1).Value = XLCellValue.FromObject(row[c]);
        }

        if (r > headerRow)
        {
            foreach (var (col, fmt) in formats)
                ws.Range(headerRow + 1, col, r, col).Style.NumberFormat.Format = fmt;

            if (statusColumn is int sc)
            {
                // Same meaning as the dashboard badges; the text itself stays, colour only supports it.
                for (int i = headerRow + 1; i <= r; i++)
                {
                    var cell = ws.Cell(i, sc);
                    var fill = cell.GetString() switch
                    {
                        "KRITIK ZARAR" or "YUKSEK KAYIP RISKI" => XLColor.FromHtml("#FDE8E8"),
                        "DUSUK MARJ RISKI" or "UYARI - TAKIP ET" => XLColor.FromHtml("#FFF4E0"),
                        _ => XLColor.NoColor
                    };
                    cell.Style.Fill.BackgroundColor = fill;
                }
            }

            // A real Excel table: filter buttons and banded rows for free.
            var table = ws.Range(headerRow, 1, r, headers.Length).CreateTable();
            table.Theme = XLTableTheme.TableStyleLight9;
        }

        ws.SheetView.FreezeRows(headerRow);
        ws.Columns(1, headers.Length).AdjustToContents(headerRow, r);
        foreach (var col in ws.Columns(1, headers.Length))
            col.Width = Math.Min(Math.Max(col.Width, 12), 40);
    }

    private static void Header(IXLRange range, string[] labels)
    {
        for (int i = 0; i < labels.Length; i++)
            range.Cell(1, i + 1).Value = labels[i];
        range.Style.Font.SetBold().Font.SetFontColor(XLColor.White)
            .Fill.SetBackgroundColor(XLColor.FromHtml("#1F3864"))
            .Alignment.SetWrapText();
    }
}
