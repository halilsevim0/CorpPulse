"""
CorpPulse - Management analysis workbook (Excel)

Pulls raw, line-level data from CorpPulseDB and writes an .xlsx in which every
analysis number is an Excel FORMULA over that data (SUMIFS / COUNTIFS / ...),
not a pasted result. A manager or auditor can click any cell and trace it back
to the invoice lines, and can change the levers on 'Varsayımlar' (reference
date, discount caps, thresholds) to see the effect immediately.

Usage (from the repository root):
    pip install openpyxl pyodbc
    python scripts/export_analysis_xlsx.py [--server .\\SQLEXPRESS] [--out reports/CorpPulse_Analysis.xlsx]
"""
import argparse
import datetime as dt
from pathlib import Path

import pyodbc
from openpyxl import Workbook
from openpyxl.chart import BarChart, LineChart, Reference
from openpyxl.comments import Comment
from openpyxl.styles import Alignment, Border, Font, PatternFill, Side
from openpyxl.utils import get_column_letter
from openpyxl.worksheet.datavalidation import DataValidation

# ---------------------------------------------------------------- styling
FONT = "Arial"
F_BASE = Font(name=FONT, size=10)
F_TITLE = Font(name=FONT, size=14, bold=True)
F_SUB = Font(name=FONT, size=10, italic=True, color="595959")
F_HEAD = Font(name=FONT, size=10, bold=True, color="FFFFFF")
F_BOLD = Font(name=FONT, size=10, bold=True)
F_INPUT = Font(name=FONT, size=10, color="0000FF")          # blue = hardcoded input / lever
F_LINK = Font(name=FONT, size=10, color="008000")           # green = link to another sheet
F_LINK_BOLD = Font(name=FONT, size=10, color="008000", bold=True)
FILL_HEAD = PatternFill("solid", fgColor="1F3864")
FILL_INPUT = PatternFill("solid", fgColor="FFFF00")         # yellow = key assumption, editable
FILL_TOTAL = PatternFill("solid", fgColor="F2F2F2")
THIN = Side(style="thin", color="BFBFBF")
BOX = Border(top=THIN, bottom=THIN, left=THIN, right=THIN)

TL = '#,##0;(#,##0);"-"'          # Turkish lira, unit named in the header
PCT = '0.0%;(0.0%);"-"'
INT = '#,##0;(#,##0);"-"'
DATE = "yyyy-mm-dd"

# Sheet names. Always referenced quoted ('Name'!A1) so spaces/Turkish chars are safe.
S_SUM, S_TREND, S_PROF, S_SCEN = "Özet", "Trend", "Kârlılık", "Senaryo"
S_AGING, S_RISK, S_ASSUME = "Yaşlandırma", "Riskli Müşteriler", "Varsayımlar"
S_LINES, S_OVD, S_CUST = "Veri_Satırlar", "Veri_Gecikmiş", "Veri_Müşteriler"


def q(sheet: str) -> str:
    return "'" + sheet + "'"


# ---------------------------------------------------------------- data
SQL_LINES = """
SELECT d.DetailId, d.InvoiceId, i.InvoiceDate, c.CompanyName, c.Segment, p.ProductName,
       d.Quantity, d.UnitPrice, d.DiscountRate, d.UnitCostAtSale
FROM dbo.InvoiceDetails d
JOIN dbo.Invoices  i ON i.InvoiceId  = d.InvoiceId
JOIN dbo.Customers c ON c.CustomerId = i.CustomerId
JOIN dbo.Products  p ON p.ProductId  = d.ProductId
ORDER BY i.InvoiceDate, d.DetailId;
"""

SQL_OVERDUE = """
SELECT i.InvoiceId, c.CompanyName, c.Segment, i.InvoiceDate, i.DueDate,
       CAST(SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS DECIMAL(18,2)) AS Amount
FROM dbo.Invoices i
JOIN dbo.Customers c      ON c.CustomerId = i.CustomerId
JOIN dbo.InvoiceDetails d ON d.InvoiceId  = i.InvoiceId
WHERE i.Status = 'Overdue'
GROUP BY i.InvoiceId, c.CompanyName, c.Segment, i.InvoiceDate, i.DueDate
ORDER BY i.DueDate;
"""

# Same logic as vw_CustomerChurnRisk, but without the CASE: the workbook
# re-applies the churn rule with a formula so the thresholds stay editable.
SQL_CUSTOMERS = """
WITH InvoiceTotals AS (
    SELECT i.InvoiceId, i.CustomerId, i.InvoiceDate,
           SUM(d.Quantity * d.UnitPrice * (1 - d.DiscountRate)) AS InvoiceAmount
    FROM dbo.Invoices i JOIN dbo.InvoiceDetails d ON d.InvoiceId = i.InvoiceId
    GROUP BY i.InvoiceId, i.CustomerId, i.InvoiceDate
), CustomerStats AS (
    SELECT CustomerId, MAX(InvoiceDate) AS LastOrderDate, COUNT(*) AS TotalOrders,
           SUM(InvoiceAmount) AS TotalRevenue
    FROM InvoiceTotals GROUP BY CustomerId
)
SELECT c.CompanyName, c.Segment, c.Industry, s.LastOrderDate,
       ISNULL(s.TotalOrders, 0) AS TotalOrders,
       CAST(ISNULL(s.TotalRevenue, 0) AS DECIMAL(18,2)) AS TotalRevenue
FROM dbo.Customers c LEFT JOIN CustomerStats s ON s.CustomerId = c.CustomerId
WHERE c.IsActive = 1
ORDER BY c.CompanyName;
"""


def fetch(server: str):
    driver = next((d for d in ("ODBC Driver 18 for SQL Server", "ODBC Driver 17 for SQL Server")
                   if d in pyodbc.drivers()), "SQL Server")
    conn = pyodbc.connect(f"DRIVER={{{driver}}};SERVER={server};DATABASE=CorpPulseDB;"
                          "Trusted_Connection=yes;TrustServerCertificate=yes;")
    with conn:
        cur = conn.cursor()
        lines = cur.execute(SQL_LINES).fetchall()
        overdue = cur.execute(SQL_OVERDUE).fetchall()
        customers = cur.execute(SQL_CUSTOMERS).fetchall()
    return lines, overdue, customers


# ---------------------------------------------------------------- helpers
def header(ws, row, labels, widths=None):
    for i, text in enumerate(labels, start=1):
        c = ws.cell(row=row, column=i, value=text)
        c.font, c.fill, c.border = F_HEAD, FILL_HEAD, BOX
        c.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
    ws.row_dimensions[row].height = 30
    if widths:
        for i, w in enumerate(widths, start=1):
            ws.column_dimensions[get_column_letter(i)].width = w


def title(ws, text, sub=None):
    ws["A1"] = text
    ws["A1"].font = F_TITLE
    if sub:
        ws["A2"] = sub
        ws["A2"].font = F_SUB


def put(ws, ref, value, fmt=None, font=F_BASE, fill=None, box=True):
    c = ws[ref]
    c.value = value
    c.font = font
    if fmt:
        c.number_format = fmt
    if fill:
        c.fill = fill
    if box:
        c.border = BOX
    return c


def fix_chart(chart):
    chart.roundedCorners = False
    if chart.legend is not None:
        chart.legend.overlay = False
        chart.legend.position = "b"
    chart.x_axis.delete = False
    chart.y_axis.delete = False


# ---------------------------------------------------------------- build
def build(lines, overdue, customers, out: Path):
    wb = Workbook()
    ws_sum = wb.active
    ws_sum.title = S_SUM
    ws_trend = wb.create_sheet(S_TREND)
    ws_prof = wb.create_sheet(S_PROF)
    ws_scen = wb.create_sheet(S_SCEN)
    ws_aging = wb.create_sheet(S_AGING)
    ws_risk = wb.create_sheet(S_RISK)
    ws_as = wb.create_sheet(S_ASSUME)
    ws_l = wb.create_sheet(S_LINES)
    ws_o = wb.create_sheet(S_OVD)
    ws_c = wb.create_sheet(S_CUST)

    A = q(S_ASSUME)
    REF, POS, CAP_A, CAP_B = f"{A}!$B$5", f"{A}!$B$6", f"{A}!$B$7", f"{A}!$B$8"
    CH_HI, CH_WARN, MARGIN_THR = f"{A}!$B$9", f"{A}!$B$10", f"{A}!$B$11"

    # ---- Varsayımlar (levers) -----------------------------------------
    title(ws_as, "Varsayımlar ve parametreler",
          "Sarı hücreler değiştirilebilir; tüm sayfalar bu değerlerle yeniden hesaplanır.")
    header(ws_as, 4, ["Parametre", "Değer", "Açıklama"], [34, 22, 80])
    params = [
        ("Referans tarihi", dt.date(2026, 12, 1), DATE,
         "Gecikme ve churn günleri bu tarihe göre sayılır (SQL view'larıyla aynı: 2026-12-01)."),
        ("Analiz edilen ürün", "POS Terminal Hardware", None,
         "Kârlılık ve Senaryo sayfalarında incelenen ürün."),
        ("İndirim tavanı A", 0.10, PCT,
         "Senaryo: bu oranın üzerindeki indirimler tavana çekilir. Varsayım: satış adedi değişmez."),
        ("İndirim tavanı B", 0.05, PCT, "İkinci senaryo tavanı (aynı varsayım)."),
        ("Churn: yüksek risk eşiği (gün)", 90, INT,
         "Son siparişten bu yana gün > eşik ise YUKSEK KAYIP RISKI (iş kuralı BR-11)."),
        ("Churn: uyarı eşiği (gün)", 60, INT,
         "Gün ≥ eşik ise UYARI - TAKIP ET (iş kuralı BR-12)."),
        ("Düşük marj eşiği", 0.10, PCT,
         "Marj < eşik ise DUSUK MARJ RISKI; net kâr < 0 ise KRITIK ZARAR (BR-05..07)."),
    ]
    for i, (name, val, fmt, note) in enumerate(params, start=5):
        put(ws_as, f"A{i}", name)
        put(ws_as, f"B{i}", val, fmt, F_INPUT, FILL_INPUT)
        put(ws_as, f"C{i}", note)
    dv = DataValidation(type="decimal", operator="between", formula1="0", formula2="0.5",
                        showErrorMessage=True, error="0% ile 50% arasında bir oran girin.")
    ws_as.add_data_validation(dv)
    dv.add("B7:B8")

    ws_as["A14"] = "Kaynak"
    ws_as["A14"].font = F_BOLD
    notes = [
        "Veri: CorpPulseDB (SQL Server) - Invoices, InvoiceDetails, Customers, Products. Dönem: Aralık 2025 - Kasım 2026.",
        "Üretim: scripts/export_analysis_xlsx.py. Veri sayfaları (Veri_*) ham satırlardır; analiz sayfalarındaki her rakam formüldür.",
        "Satır hesabı: Net ciro = Miktar × Birim fiyat × (1 - İndirim); Net kâr = Net ciro - Miktar × Satış anındaki birim maliyet.",
        "Renkler: mavi yazı = elle girilen değer, sarı dolgu = değiştirilebilir varsayım, yeşil yazı = başka sayfaya bağlantı.",
        "Veri sentetiktir (scripts/generate_data.py, sabit seed). Gerçek müşteri bilgisi içermez.",
        f"Dosya oluşturma tarihi: {dt.date.today().isoformat()}",
    ]
    for i, n in enumerate(notes, start=15):
        ws_as[f"A{i}"] = n
        ws_as[f"A{i}"].font = F_BASE

    # ---- Veri_Satırlar (line level) -----------------------------------
    title(ws_l, "Fatura satırları (ham veri + satır formülleri)",
          "A-K: veritabanından. L-Q: formül. Filtre ve sıralama serbesttir.")
    cols = ["Satır No", "Fatura No", "Fatura Tarihi", "Ay", "Müşteri", "Segment", "Ürün", "Miktar",
            "Birim Fiyat (₺)", "İndirim", "Birim Maliyet (₺)", "Net Ciro (₺)", "Net Kâr (₺)",
            "İndirim Bandı", "Zararlı Satır (1/0)", "Net Kâr - Tavan A (₺)", "Net Kâr - Tavan B (₺)"]
    header(ws_l, 4, cols, [9, 9, 12, 9, 28, 11, 26, 8, 13, 9, 13, 14, 14, 12, 11, 15, 15])
    first = 5
    for r, ln in enumerate(lines, start=first):
        inv_date = ln.InvoiceDate if isinstance(ln.InvoiceDate, dt.date) else dt.date.fromisoformat(str(ln.InvoiceDate))
        vals = [ln.DetailId, ln.InvoiceId, inv_date, inv_date.strftime("%Y-%m"), ln.CompanyName,
                ln.Segment, ln.ProductName, int(ln.Quantity), float(ln.UnitPrice),
                float(ln.DiscountRate), float(ln.UnitCostAtSale)]
        for ci, v in enumerate(vals, start=1):
            ws_l.cell(row=r, column=ci, value=v).font = F_BASE
        ws_l.cell(row=r, column=3).number_format = DATE
        ws_l.cell(row=r, column=9).number_format = "#,##0.00"
        ws_l.cell(row=r, column=10).number_format = PCT
        ws_l.cell(row=r, column=11).number_format = "#,##0.00"
        f = {
            12: f"=H{r}*I{r}*(1-J{r})",
            13: f"=L{r}-H{r}*K{r}",
            14: f'=IF(J{r}<0.1,"0-10%",IF(J{r}<0.2,"10-20%","20%+"))',
            15: f"=IF(I{r}*(1-J{r})<K{r},1,0)",
            16: f"=H{r}*(I{r}*(1-MIN(J{r},{CAP_A}))-K{r})",
            17: f"=H{r}*(I{r}*(1-MIN(J{r},{CAP_B}))-K{r})",
        }
        for ci, formula in f.items():
            c = ws_l.cell(row=r, column=ci, value=formula)
            c.font = F_BASE
            c.number_format = TL if ci in (12, 13, 16, 17) else INT
    last = first + len(lines) - 1
    ws_l.freeze_panes = "A5"
    ws_l.auto_filter.ref = f"A4:Q{last}"

    L = q(S_LINES)

    def lc(col):  # absolute column range on the lines sheet
        return f"{L}!${col}${first}:${col}${last}"

    # ---- Veri_Gecikmiş (overdue invoices) -----------------------------
    title(ws_o, "Vadesi geçmiş faturalar (Status = 'Overdue')",
          "A-F: veritabanından (tutar = fatura satırlarının net toplamı). G-H: formül.")
    header(ws_o, 4, ["Fatura No", "Müşteri", "Segment", "Fatura Tarihi", "Vade Tarihi",
                     "Tutar (₺)", "Gecikme (gün)", "Yaş Kovası"], [9, 28, 11, 12, 12, 14, 12, 14])
    o_first = 5
    for r, ov in enumerate(overdue, start=o_first):
        vals = [ov.InvoiceId, ov.CompanyName, ov.Segment, ov.InvoiceDate, ov.DueDate, float(ov.Amount)]
        for ci, v in enumerate(vals, start=1):
            ws_o.cell(row=r, column=ci, value=v).font = F_BASE
        ws_o.cell(row=r, column=4).number_format = DATE
        ws_o.cell(row=r, column=5).number_format = DATE
        ws_o.cell(row=r, column=6).number_format = TL
        c = ws_o.cell(row=r, column=7, value=f"={REF}-E{r}")
        c.font, c.number_format = F_BASE, INT
        c = ws_o.cell(row=r, column=8,
                      value=f'=IF(G{r}<=30,"1) 1-30 gün",IF(G{r}<=60,"2) 31-60 gün",IF(G{r}<=90,"3) 61-90 gün","4) 90+ gün")))')
        c.font = F_BASE
    o_last = o_first + len(overdue) - 1
    ws_o.freeze_panes = "A5"
    ws_o.auto_filter.ref = f"A4:H{o_last}"
    O = q(S_OVD)

    def oc(col):
        return f"{O}!${col}${o_first}:${col}${o_last}"

    # ---- Veri_Müşteriler (customer stats + churn rule) ----------------
    title(ws_c, "Aktif müşteriler: sipariş geçmişi ve churn durumu",
          "A-F: veritabanından. G-J: formül (churn kuralı Varsayımlar'daki eşiklerle).")
    header(ws_c, 4, ["Müşteri", "Segment", "Sektör", "Son Sipariş", "Sipariş Sayısı",
                     "Toplam Ciro (₺)", "Son Siparişten Beri (gün)", "Müşteri Durumu",
                     "Gecikmiş Borç (₺)", "Gecikmiş Fatura"], [28, 11, 16, 12, 10, 15, 13, 22, 15, 10])
    c_first = 5
    for r, cu in enumerate(customers, start=c_first):
        vals = [cu.CompanyName, cu.Segment, cu.Industry, cu.LastOrderDate, int(cu.TotalOrders),
                float(cu.TotalRevenue)]
        for ci, v in enumerate(vals, start=1):
            ws_c.cell(row=r, column=ci, value=v).font = F_BASE
        ws_c.cell(row=r, column=4).number_format = DATE
        ws_c.cell(row=r, column=5).number_format = INT
        ws_c.cell(row=r, column=6).number_format = TL
        fs = {
            7: (f'=IF(D{r}="","",{REF}-D{r})', INT),
            8: (f'=IF(D{r}="","YUKSEK KAYIP RISKI",IF(G{r}>{CH_HI},"YUKSEK KAYIP RISKI",'
                f'IF(G{r}>={CH_WARN},"UYARI - TAKIP ET","AKTIF")))', None),
            9: (f"=SUMIFS({oc('F')},{oc('B')},A{r})", TL),
            10: (f"=COUNTIFS({oc('B')},A{r})", INT),
        }
        for ci, (formula, fmt) in fs.items():
            c = ws_c.cell(row=r, column=ci, value=formula)
            c.font = F_BASE
            if fmt:
                c.number_format = fmt
    c_last = c_first + len(customers) - 1
    ws_c.freeze_panes = "B5"
    ws_c.auto_filter.ref = f"A4:J{c_last}"
    C = q(S_CUST)

    def cc(col):
        return f"{C}!${col}${c_first}:${col}${c_last}"

    # ---- Trend ---------------------------------------------------------
    months = sorted({ln.InvoiceDate.strftime("%Y-%m") for ln in lines})
    title(ws_trend, "1. Aylık trend: ciro artıyor, marj düşüyor",
          "Kaynak: Veri_Satırlar. Her rakam SUMIFS / AVERAGEIFS formülüdür.")
    header(ws_trend, 4, ["Ay", "Net Ciro (₺)", "Net Kâr (₺)", "Net Marj", "Ort. İndirim", "Satır Sayısı"],
           [12, 16, 16, 11, 12, 11])
    t_first = 5
    for r, m in enumerate(months, start=t_first):
        put(ws_trend, f"A{r}", m)
        put(ws_trend, f"B{r}", f"=SUMIFS({lc('L')},{lc('D')},A{r})", TL)
        put(ws_trend, f"C{r}", f"=SUMIFS({lc('M')},{lc('D')},A{r})", TL)
        put(ws_trend, f"D{r}", f"=IF(B{r}=0,0,C{r}/B{r})", PCT)
        put(ws_trend, f"E{r}", f"=AVERAGEIFS({lc('J')},{lc('D')},A{r})", PCT)
        put(ws_trend, f"F{r}", f"=COUNTIFS({lc('D')},A{r})", INT)
    t_last = t_first + len(months) - 1
    tr = t_last + 1
    put(ws_trend, f"A{tr}", "Toplam", font=F_BOLD, fill=FILL_TOTAL)
    put(ws_trend, f"B{tr}", f"=SUM(B{t_first}:B{t_last})", TL, F_BOLD, FILL_TOTAL)
    put(ws_trend, f"C{tr}", f"=SUM(C{t_first}:C{t_last})", TL, F_BOLD, FILL_TOTAL)
    put(ws_trend, f"D{tr}", f"=IF(B{tr}=0,0,C{tr}/B{tr})", PCT, F_BOLD, FILL_TOTAL)
    put(ws_trend, f"E{tr}", f"=AVERAGE({lc('J')})", PCT, F_BOLD, FILL_TOTAL)
    put(ws_trend, f"F{tr}", f"=SUM(F{t_first}:F{t_last})", INT, F_BOLD, FILL_TOTAL)
    cr = tr + 2
    put(ws_trend, f"A{cr}", "Marj değişimi (puan)", font=F_BOLD, box=False)
    put(ws_trend, f"D{cr}", f"=D{t_last}-D{t_first}", PCT, F_BOLD)
    put(ws_trend, f"A{cr + 1}", "İndirim değişimi (puan)", font=F_BOLD, box=False)
    put(ws_trend, f"E{cr + 1}", f"=E{t_last}-E{t_first}", PCT, F_BOLD)
    put(ws_trend, f"A{cr + 2}", "Ciro büyümesi (son ay / ilk ay)", font=F_BOLD, box=False)
    put(ws_trend, f"B{cr + 2}", f"=IF(B{t_first}=0,0,B{t_last}/B{t_first})", '0.0"x"', F_BOLD)
    TREND_MARGIN_DELTA, TREND_TOTAL_ROW = f"{q(S_TREND)}!D{cr}", tr

    ch = LineChart()
    ch.title = "Net marj ve ortalama indirim (aylık)"
    ch.y_axis.title = "Oran"
    ch.y_axis.number_format = "0%"
    ch.y_axis.scaling.min = 0
    ch.height, ch.width = 8, 18
    ch.add_data(Reference(ws_trend, min_col=4, max_col=5, min_row=4, max_row=t_last), titles_from_data=True)
    ch.set_categories(Reference(ws_trend, min_col=1, min_row=t_first, max_row=t_last))
    ch.series[0].graphicalProperties.line.solidFill = "2A78D6"
    ch.series[0].graphicalProperties.line.width = 28000
    ch.series[1].graphicalProperties.line.solidFill = "8C8C8C"
    fix_chart(ch)
    ch.title.overlay = False
    ch.y_axis.title.overlay = False
    ws_trend.add_chart(ch, "H4")

    # ---- Kârlılık (product x segment + POS discount bands) ------------
    products = sorted({ln.ProductName for ln in lines})
    title(ws_prof, "2. Kârlılık: ürün × segment ve POS indirim bantları",
          "Durum kuralı: net kâr < 0 → KRITIK ZARAR; marj < eşik → DUSUK MARJ RISKI; aksi halde SAGLIKLI.")
    header(ws_prof, 4, ["Ürün", "Segment", "Satılan Adet", "Net Ciro (₺)", "Net Kâr (₺)", "Marj", "Durum"],
           [26, 12, 12, 15, 15, 10, 20])
    r = 5
    for p in products:
        for seg in ("Enterprise", "SME"):
            put(ws_prof, f"A{r}", p)
            put(ws_prof, f"B{r}", seg)
            put(ws_prof, f"C{r}", f"=SUMIFS({lc('H')},{lc('G')},A{r},{lc('F')},B{r})", INT)
            put(ws_prof, f"D{r}", f"=SUMIFS({lc('L')},{lc('G')},A{r},{lc('F')},B{r})", TL)
            put(ws_prof, f"E{r}", f"=SUMIFS({lc('M')},{lc('G')},A{r},{lc('F')},B{r})", TL)
            put(ws_prof, f"F{r}", f"=IF(D{r}=0,0,E{r}/D{r})", PCT)
            put(ws_prof, f"G{r}", f'=IF(E{r}<0,"KRITIK ZARAR",IF(F{r}<{MARGIN_THR},"DUSUK MARJ RISKI","SAGLIKLI"))')
            r += 1
    p_last = r - 1
    put(ws_prof, f"A{r}", "Toplam", font=F_BOLD, fill=FILL_TOTAL)
    put(ws_prof, f"B{r}", "", fill=FILL_TOTAL)
    put(ws_prof, f"C{r}", f"=SUM(C5:C{p_last})", INT, F_BOLD, FILL_TOTAL)
    put(ws_prof, f"D{r}", f"=SUM(D5:D{p_last})", TL, F_BOLD, FILL_TOTAL)
    put(ws_prof, f"E{r}", f"=SUM(E5:E{p_last})", TL, F_BOLD, FILL_TOTAL)
    put(ws_prof, f"F{r}", f"=IF(D{r}=0,0,E{r}/D{r})", PCT, F_BOLD, FILL_TOTAL)
    put(ws_prof, f"G{r}", f'=COUNTIF(G5:G{p_last},"KRITIK ZARAR")&" kritik satır"', font=F_BOLD, fill=FILL_TOTAL)
    PROF_STATUS = f"{q(S_PROF)}!$G$5:$G${p_last}"
    PROF_PROFIT = f"{q(S_PROF)}!$E$5:$E${p_last}"

    b0 = r + 3
    ws_prof[f"A{b0 - 1}"] = "Kök neden: analiz edilen ürünün indirim bantlarına göre kârı"
    ws_prof[f"A{b0 - 1}"].font = F_BOLD
    header(ws_prof, b0, ["Segment", "İndirim Bandı", "Satır", "Zararlı Satır", "Zararlı Payı",
                         "Net Kâr (₺)", "Ort. İndirim"])
    rr = b0 + 1
    for seg in ("Enterprise", "SME"):
        seg_first = rr
        for band in ("0-10%", "10-20%", "20%+"):
            crit = f"{lc('G')},{POS},{lc('F')},A{rr},{lc('N')},B{rr}"
            put(ws_prof, f"A{rr}", seg)
            put(ws_prof, f"B{rr}", band)
            put(ws_prof, f"C{rr}", f"=COUNTIFS({crit})", INT)
            put(ws_prof, f"D{rr}", f"=COUNTIFS({crit},{lc('O')},1)", INT)
            put(ws_prof, f"E{rr}", f"=IF(C{rr}=0,0,D{rr}/C{rr})", PCT)
            put(ws_prof, f"F{rr}", f"=SUMIFS({lc('M')},{crit})", TL)
            put(ws_prof, f"G{rr}", f"=IF(C{rr}=0,0,AVERAGEIFS({lc('J')},{crit}))", PCT)
            rr += 1
        put(ws_prof, f"A{rr}", f"{seg} toplam", font=F_BOLD, fill=FILL_TOTAL)
        put(ws_prof, f"B{rr}", "", fill=FILL_TOTAL)
        put(ws_prof, f"C{rr}", f"=SUM(C{seg_first}:C{rr - 1})", INT, F_BOLD, FILL_TOTAL)
        put(ws_prof, f"D{rr}", f"=SUM(D{seg_first}:D{rr - 1})", INT, F_BOLD, FILL_TOTAL)
        put(ws_prof, f"E{rr}", f"=IF(C{rr}=0,0,D{rr}/C{rr})", PCT, F_BOLD, FILL_TOTAL)
        put(ws_prof, f"F{rr}", f"=SUM(F{seg_first}:F{rr - 1})", TL, F_BOLD, FILL_TOTAL)
        put(ws_prof, f"G{rr}", f"=AVERAGEIFS({lc('J')},{lc('G')},{POS},{lc('F')},\"{seg}\")", PCT, F_BOLD, FILL_TOTAL)
        rr += 1
    ws_prof[f"A{rr + 1}"] = ("Okuma: zarar, indirimin ürünün liste marjını (%15) aştığı bantlarda başlar. "
                             "Ürün adı Varsayımlar!B6'dan değiştirilebilir.")
    ws_prof[f"A{rr + 1}"].font = F_SUB
    ws_prof.freeze_panes = "A5"

    # ---- Senaryo (what-if discount cap) -------------------------------
    title(ws_scen, "3. Senaryo: indirime tavan konsaydı?",
          "Varsayım: satış adedi değişmez (tavan yüzünden müşteri kaybı yok). Tavanlar Varsayımlar sayfasında.")
    header(ws_scen, 4, ["Senaryo", "İndirim Tavanı", "Ürün Net Kârı (₺)", "Gerçekleşene Göre Fark (₺)"],
           [30, 14, 18, 22])
    put(ws_scen, "A5", "Gerçekleşen")
    put(ws_scen, "B5", "Yok")
    put(ws_scen, "C5", f"=SUMIFS({lc('M')},{lc('G')},{POS})", TL)
    put(ws_scen, "D5", "=C5-$C$5", TL)
    put(ws_scen, "A6", "Tavan A")
    put(ws_scen, "B6", f"={CAP_A}", PCT, F_LINK)
    put(ws_scen, "C6", f"=SUMIFS({lc('P')},{lc('G')},{POS})", TL)
    put(ws_scen, "D6", "=C6-$C$5", TL)
    put(ws_scen, "A7", "Tavan B")
    put(ws_scen, "B7", f"={CAP_B}", PCT, F_LINK)
    put(ws_scen, "C7", f"=SUMIFS({lc('Q')},{lc('G')},{POS})", TL)
    put(ws_scen, "D7", "=C7-$C$5", TL)
    ws_scen["A9"] = "Ürün"
    ws_scen["A9"].font = F_BOLD
    put(ws_scen, "B9", f"={POS}", font=F_LINK, box=False)
    ws_scen["A11"] = ("Nasıl hesaplanır: her satırda indirim MIN(gerçek indirim, tavan) yapılır ve kâr yeniden "
                      "hesaplanır (Veri_Satırlar, P ve Q sütunları).")
    ws_scen["A11"].font = F_SUB
    ws_scen["A12"] = ("Sınır: tavan bazı müşterilerin satın almamasına yol açarsa gerçek kazanç bundan düşük olur; "
                      "bu tablo üst sınırı gösterir.")
    ws_scen["A12"].font = F_SUB

    bc = BarChart()
    bc.type = "col"
    bc.title = "Ürün net kârı: gerçekleşen ve tavan senaryoları"
    bc.y_axis.number_format = "#,##0"
    bc.height, bc.width = 7.5, 14
    bc.add_data(Reference(ws_scen, min_col=3, min_row=4, max_row=7), titles_from_data=True)
    bc.set_categories(Reference(ws_scen, min_col=1, min_row=5, max_row=7))
    bc.series[0].graphicalProperties.solidFill = "2A78D6"
    bc.legend = None
    fix_chart(bc)
    bc.title.overlay = False
    ws_scen.add_chart(bc, "F4")

    # ---- Yaşlandırma (aging) ------------------------------------------
    title(ws_aging, "4. Alacak yaşlandırma: nakit nerede takılı?",
          "Kaynak: Veri_Gecikmiş. Gecikme = Referans tarihi - Vade tarihi.")
    header(ws_aging, 4, ["Yaş Kovası", "Fatura", "Tutar (₺)", "Pay"], [18, 10, 16, 10])
    buckets = ["1) 1-30 gün", "2) 31-60 gün", "3) 61-90 gün", "4) 90+ gün"]
    for r, b in enumerate(buckets, start=5):
        put(ws_aging, f"A{r}", b)
        put(ws_aging, f"B{r}", f"=COUNTIFS({oc('H')},A{r})", INT)
        put(ws_aging, f"C{r}", f"=SUMIFS({oc('F')},{oc('H')},A{r})", TL)
        put(ws_aging, f"D{r}", "=IF($C$9=0,0,C{0}/$C$9)".format(r), PCT)
    put(ws_aging, "A9", "Toplam", font=F_BOLD, fill=FILL_TOTAL)
    put(ws_aging, "B9", "=SUM(B5:B8)", INT, F_BOLD, FILL_TOTAL)
    put(ws_aging, "C9", "=SUM(C5:C8)", TL, F_BOLD, FILL_TOTAL)
    put(ws_aging, "D9", "=SUM(D5:D8)", PCT, F_BOLD, FILL_TOTAL)

    ws_aging["A11"] = "Segment dağılımı"
    ws_aging["A11"].font = F_BOLD
    header(ws_aging, 12, ["Segment", "Fatura", "Tutar (₺)", "Pay"])
    for r, seg in enumerate(("Enterprise", "SME"), start=13):
        put(ws_aging, f"A{r}", seg)
        put(ws_aging, f"B{r}", f"=COUNTIFS({oc('C')},A{r})", INT)
        put(ws_aging, f"C{r}", f"=SUMIFS({oc('F')},{oc('C')},A{r})", TL)
        put(ws_aging, f"D{r}", f"=IF($C$9=0,0,C{r}/$C$9)", PCT)

    ws_aging["A16"] = "Gecikmiş alacak / toplam net ciro"
    ws_aging["A16"].font = F_BOLD
    put(ws_aging, "D16", f"=IF({q(S_TREND)}!B{TREND_TOTAL_ROW}=0,0,C9/{q(S_TREND)}!B{TREND_TOTAL_ROW})", PCT, F_BOLD)
    ws_aging["A17"] = "En eski gecikme (gün)"
    ws_aging["A17"].font = F_BOLD
    put(ws_aging, "D17", f"=MAX({oc('G')})", INT, F_BOLD)
    ws_aging["A18"] = "Borçlu müşteri sayısı"
    ws_aging["A18"].font = F_BOLD
    put(ws_aging, "D18", f'=COUNTIF({cc("I")},">0")', INT, F_BOLD)

    # Top debtors: ranking is done in Python (no SORT() in older Excel);
    # the amounts themselves are formulas, so they stay traceable.
    debt = {}
    for ov in overdue:
        debt[ov.CompanyName] = debt.get(ov.CompanyName, 0) + float(ov.Amount)
    top = sorted(debt.items(), key=lambda kv: kv[1], reverse=True)[:5]
    ws_aging["A20"] = "En büyük 5 borçlu (sıralama dosya üretilirken yapıldı)"
    ws_aging["A20"].font = F_BOLD
    header(ws_aging, 21, ["Müşteri", "Fatura", "Tutar (₺)", "Pay", "Kümülatif Pay", "En Uzun Gecikme (gün)"])
    ws_aging.column_dimensions["A"].width = 28
    ws_aging.column_dimensions["E"].width = 13
    ws_aging.column_dimensions["F"].width = 14
    for i, (name, _) in enumerate(top):
        r = 22 + i
        put(ws_aging, f"A{r}", name)
        put(ws_aging, f"B{r}", f"=COUNTIFS({oc('B')},A{r})", INT)
        put(ws_aging, f"C{r}", f"=SUMIFS({oc('F')},{oc('B')},A{r})", TL)
        put(ws_aging, f"D{r}", f"=IF($C$9=0,0,C{r}/$C$9)", PCT)
        put(ws_aging, f"E{r}", f"=SUM($D$22:D{r})", PCT)
        put(ws_aging, f"F{r}", f"=_xlfn.MAXIFS({oc('G')},{oc('B')},A{r})", INT)

    ac = BarChart()
    ac.type = "col"
    ac.title = "Gecikmiş alacak, yaş kovasına göre (₺)"
    ac.y_axis.number_format = "#,##0"
    ac.height, ac.width = 7.5, 14
    ac.add_data(Reference(ws_aging, min_col=3, min_row=4, max_row=8), titles_from_data=True)
    ac.set_categories(Reference(ws_aging, min_col=1, min_row=5, max_row=8))
    ac.series[0].graphicalProperties.solidFill = "2A78D6"
    ac.legend = None
    fix_chart(ac)
    ac.title.overlay = False
    ws_aging.add_chart(ac, "H4")

    # ---- Riskli Müşteriler (churn x overdue) --------------------------
    title(ws_risk, "5. Riskli müşteriler: sipariş vermeyi bırakan ve borcu olanlar",
          "Liste dosya üretilirken AKTIF olmayanlardan, ciroya göre sıralanarak seçildi; değerler formüldür.")
    header(ws_risk, 4, ["Müşteri", "Segment", "Son Sipariş", "Gün", "Durum", "Yıllık Ciro (₺)",
                        "Gecikmiş Borç (₺)", "Gecikmiş Fatura", "Öncelik"],
           [28, 12, 12, 8, 22, 16, 16, 10, 34])
    ref = dt.date(2026, 12, 1)
    at_risk = []
    for cu in customers:
        days = None if cu.LastOrderDate is None else (ref - cu.LastOrderDate).days
        if days is None or days >= 60:
            at_risk.append((cu.CompanyName, float(cu.TotalRevenue)))
    at_risk.sort(key=lambda kv: kv[1], reverse=True)
    rows_risk = range(5, 5 + len(at_risk))

    def look(col, r):
        return f"=INDEX({cc(col)},MATCH($A{r},{cc('A')},0))"

    for (name, _), r in zip(at_risk, rows_risk):
        put(ws_risk, f"A{r}", name)
        put(ws_risk, f"B{r}", look("B", r), font=F_LINK)
        put(ws_risk, f"C{r}", look("D", r), DATE, F_LINK)
        put(ws_risk, f"D{r}", look("G", r), INT, F_LINK)
        put(ws_risk, f"E{r}", look("H", r), font=F_LINK)
        put(ws_risk, f"F{r}", look("F", r), TL, F_LINK)
        put(ws_risk, f"G{r}", look("I", r), TL, F_LINK)
        put(ws_risk, f"H{r}", look("J", r), INT, F_LINK)
        put(ws_risk, f"I{r}", f'=IF(G{r}>0,"Tahsilat + hesap yöneticisi araması","Hesap yöneticisi araması")')
    rl = 5 + len(at_risk)
    put(ws_risk, f"A{rl}", "Toplam", font=F_BOLD, fill=FILL_TOTAL)
    for col in "BCDE":
        put(ws_risk, f"{col}{rl}", "", fill=FILL_TOTAL)
    put(ws_risk, f"F{rl}", f"=SUM(F5:F{rl - 1})", TL, F_BOLD, FILL_TOTAL)
    put(ws_risk, f"G{rl}", f"=SUM(G5:G{rl - 1})", TL, F_BOLD, FILL_TOTAL)
    put(ws_risk, f"H{rl}", f"=SUM(H5:H{rl - 1})", INT, F_BOLD, FILL_TOTAL)
    put(ws_risk, f"I{rl}", "", fill=FILL_TOTAL)
    ws_risk[f"A{rl + 2}"] = ("Not: Referans tarihi veya churn eşikleri değişirse Durum sütunu güncellenir; "
                            "listeye yeni müşteri eklemek için dosyayı yeniden üretin veya Veri_Müşteriler'i filtreleyin.")
    ws_risk[f"A{rl + 2}"].font = F_SUB

    # ---- Özet (executive summary) -------------------------------------
    title(ws_sum, "CorpPulse - Finansal Sağlık Analizi (NovaTech Bilişim A.Ş.)",
          "Dönem: Aralık 2025 - Kasım 2026 · Kaynak: CorpPulseDB · Tüm rakamlar formül; ayrıntı için ilgili sayfaya gidin.")
    header(ws_sum, 4, ["Gösterge", "Değer", "Sayfa"], [46, 18, 22])
    T, P, S, Y, R = q(S_TREND), q(S_PROF), q(S_SCEN), q(S_AGING), q(S_RISK)
    kpis = [
        ("Toplam net ciro (₺)", f"={T}!B{TREND_TOTAL_ROW}", TL, S_TREND),
        ("Net kâr marjı", f"={T}!D{TREND_TOTAL_ROW}", PCT, S_TREND),
        ("Marj değişimi, ilk aydan son aya (puan)", f"={TREND_MARGIN_DELTA}", PCT, S_TREND),
        ("KRITIK ZARAR durumundaki ürün × segment sayısı", f'=COUNTIF({PROF_STATUS},"KRITIK ZARAR")', INT, S_PROF),
        ("Bu satırların toplam zararı (₺)", f'=SUMIFS({PROF_PROFIT},{PROF_STATUS},"KRITIK ZARAR")', TL, S_PROF),
        ("Tavan A ile kazanılacak ek kâr (₺)", f"={S}!D6", TL, S_SCEN),
        ("Gecikmiş alacak (₺)", f"={Y}!C9", TL, S_AGING),
        ("Gecikmiş alacak / net ciro", f"={Y}!D16", PCT, S_AGING),
        ("90 günü aşan alacak payı", f"={Y}!D8", PCT, S_AGING),
        ("SME segmentinin gecikmiş alacak payı", f"={Y}!D14", PCT, S_AGING),
        ("AKTIF olmayan müşteri sayısı", f'=COUNTIF({cc("H")},"<>AKTIF")', INT, S_RISK),
        ("Bu müşterilerin yıllık cirosu (₺)", f"={R}!F{rl}", TL, S_RISK),
        ("Bu müşterilerin gecikmiş borcu (₺)", f"={R}!G{rl}", TL, S_RISK),
    ]
    for r, (label, formula, fmt, sheet) in enumerate(kpis, start=5):
        put(ws_sum, f"A{r}", label)
        put(ws_sum, f"B{r}", formula, fmt, F_LINK_BOLD)
        c = put(ws_sum, f"C{r}", sheet)
        c.hyperlink = f"#{q(sheet)}!A1"
        c.font = Font(name=FONT, size=10, color="0563C1", underline="single")
    k_last = 4 + len(kpis)

    f0 = k_last + 2
    ws_sum[f"A{f0}"] = "Bulgular ve önerilen aksiyonlar"
    ws_sum[f"A{f0}"].font = F_BOLD
    findings = [
        "1) Marj erimesi: ciro büyürken net marj düştü ve ortalama indirim yükseldi. Zararın kaynağı POS Terminal "
        "Hardware; yüksek indirim bantlarında satırların neredeyse tamamı zararlı. → POS indirimine tavan ve "
        "%10 üzeri indirime onay zorunluluğu.",
        "2) Nakit sıkışması: gecikmiş alacağın yarıdan fazlası 90 günü aşmış ve büyük kısmı SME'de. "
        "→ SME vade koşullarını sıkılaştır, en büyük borçlularla tahsilat görüşmesi başlat.",
        "3) Müşteri kaybı: sipariş vermeyi bırakan müşterilerin hepsinin gecikmiş borcu var. "
        "→ Bu müşteriler için tahsilat ve hesap yöneticisi aramasını aynı hafta içinde yap.",
    ]
    for i, text in enumerate(findings, start=f0 + 1):
        ws_sum.merge_cells(f"A{i}:C{i}")
        ws_sum[f"A{i}"] = text
        ws_sum[f"A{i}"].font = F_BASE
        ws_sum[f"A{i}"].alignment = Alignment(wrap_text=True, vertical="top")
        ws_sum.row_dimensions[i].height = 42
    g0 = f0 + 5
    ws_sum[f"A{g0}"] = "Sayfa rehberi"
    ws_sum[f"A{g0}"].font = F_BOLD
    guide = [
        (S_TREND, "Aylık ciro, kâr, marj ve indirim + grafik"),
        (S_PROF, "Ürün × segment kârlılık durumu ve POS indirim bantları"),
        (S_SCEN, "İndirim tavanı senaryosu (tavanı Varsayımlar'dan değiştirin)"),
        (S_AGING, "Gecikmiş alacak yaşlandırma, segment ve en büyük borçlular"),
        (S_RISK, "Sipariş vermeyi bırakan müşteriler ve borçları"),
        (S_ASSUME, "Referans tarihi, eşikler, tavanlar ve kaynak notları"),
        (S_LINES, "Ham veri: fatura satırları (filtrelenebilir)"),
    ]
    for i, (sheet, desc) in enumerate(guide, start=g0 + 1):
        c = ws_sum.cell(row=i, column=1, value=sheet)
        c.hyperlink = f"#{q(sheet)}!A1"
        c.font = Font(name=FONT, size=10, color="0563C1", underline="single")
        ws_sum.cell(row=i, column=2, value=desc).font = F_BASE
    ws_sum.column_dimensions["B"].width = 18
    ws_sum["B5"].comment = Comment("Trend sayfasındaki toplam satırına bağlıdır.", "CorpPulse")

    # tab colours: analysis vs data
    for ws in (ws_sum,):
        ws.sheet_properties.tabColor = "1F3864"
    for ws in (ws_l, ws_o, ws_c):
        ws.sheet_properties.tabColor = "A6A6A6"
    ws_as.sheet_properties.tabColor = "FFC000"
    for ws in wb.worksheets:
        ws.sheet_view.showGridLines = ws.title.startswith("Veri_")

    # openpyxl stores formulas without cached results; make Excel compute all on open.
    wb.calculation.fullCalcOnLoad = True
    out.parent.mkdir(parents=True, exist_ok=True)
    wb.save(out)
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--server", default=r".\SQLEXPRESS")
    ap.add_argument("--out", default="reports/CorpPulse_Analysis.xlsx")
    args = ap.parse_args()
    lines, overdue, customers = fetch(args.server)
    path = build(lines, overdue, customers, Path(args.out))
    print(f"Wrote {path} ({len(lines)} lines, {len(overdue)} overdue invoices, {len(customers)} customers)")


if __name__ == "__main__":
    main()
