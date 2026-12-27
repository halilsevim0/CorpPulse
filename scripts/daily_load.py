"""
CorpPulse - daily load: validate the day's ERP export and load it into CorpPulseDB.

Input folder (one per day), e.g. data/incoming/2026-12-01/
  invoices.csv       InvoiceId,CustomerId,InvoiceDate,DueDate,PaidDate
  invoice_lines.csv  InvoiceId,ProductId,Quantity,UnitPrice,DiscountRate,UnitCostAtSale

What it does, in ONE transaction:
  1. Validate every invoice and its lines. A bad invoice is rejected as a whole and
     written to rejected.csv with the reason. If more than --max-reject-pct of the
     invoices are bad, nothing is loaded (the file itself is probably broken).
  2. Insert new invoices with their lines. For an invoice that already exists, only a
     newly arrived payment date is applied. Past amounts are never rewritten.
  3. Derive Status from the dates (FRD A-01 / DQ-01): paid -> Paid, past due -> Overdue,
     otherwise Pending. This includes older invoices that became overdue since the last run.
  4. Check the result. If a check fails, everything is rolled back.
  5. Write one row to dbo.LoadLog, so each run can be traced.

Running the same day twice changes nothing the second time.

Run:  python scripts/daily_load.py --date 2026-12-01 --server .\\SQLEXPRESS [--dry-run]
Exit code: 0 = loaded, 1 = nothing loaded (so Task Scheduler shows the failure).
"""

import argparse
import csv
import sys
from datetime import date, datetime
from decimal import Decimal, InvalidOperation
from pathlib import Path

INVOICE_COLUMNS = ["InvoiceId", "CustomerId", "InvoiceDate", "DueDate", "PaidDate"]
LINE_COLUMNS = ["InvoiceId", "ProductId", "Quantity", "UnitPrice", "DiscountRate", "UnitCostAtSale"]
ROOT = Path(__file__).resolve().parent.parent


class LoadError(Exception):
    """The load must stop and leave the database unchanged."""


# ---------------------------------------------------------------- read + validate
def read_csv(path: Path, columns: list[str]) -> list[dict]:
    if not path.exists():
        raise LoadError(f"File not found: {path}")
    with path.open(encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        missing = [c for c in columns if c not in (reader.fieldnames or [])]
        if missing:
            raise LoadError(f"{path.name}: missing column(s) {', '.join(missing)}")
        return [{c: (row[c] or "").strip() for c in columns} for row in reader]


def number(text: str) -> Decimal:
    value = Decimal(text)
    if not value.is_finite():               # Decimal accepts 'NaN' and 'Infinity'
        raise InvalidOperation
    return value


def parse_line(row: dict, product_ids: set[int]) -> tuple:
    pid, qty = int(row["ProductId"]), int(row["Quantity"])
    price, disc, cost = (number(row[c]) for c in ("UnitPrice", "DiscountRate", "UnitCostAtSale"))
    if pid not in product_ids:
        raise ValueError(f"unknown product {pid}")
    if qty <= 0:
        raise ValueError("quantity must be positive")
    if price < 0 or cost < 0:
        raise ValueError("price and cost cannot be negative")
    if not 0 <= disc <= 1:
        raise ValueError("discount must be between 0 and 1 (0.15 = 15%)")
    return pid, qty, price, disc, cost


def validate(invoices, lines, customer_ids: set[int], product_ids: set[int], run_date: date):
    """Return (good, rejected). good: list of invoice dicts with parsed values and lines."""
    lines_by_invoice: dict[str, list[dict]] = {}
    for row in lines:
        lines_by_invoice.setdefault(row["InvoiceId"], []).append(row)
    ids = [row["InvoiceId"] for row in invoices]

    good, rejected = [], []
    for row in invoices:
        try:
            if ids.count(row["InvoiceId"]) > 1:
                raise ValueError("invoice appears more than once in the file")
            invoice_id, customer_id = int(row["InvoiceId"]), int(row["CustomerId"])
            issued, due = date.fromisoformat(row["InvoiceDate"]), date.fromisoformat(row["DueDate"])
            paid = date.fromisoformat(row["PaidDate"]) if row["PaidDate"] else None
            if customer_id not in customer_ids:
                raise ValueError(f"unknown customer {customer_id}")
            if due < issued:
                raise ValueError("due date is before invoice date")
            if issued > run_date:
                raise ValueError("invoice date is in the future")
            if paid and not issued <= paid <= run_date:
                raise ValueError("paid date is before the invoice date or in the future")
            own_lines = lines_by_invoice.get(row["InvoiceId"], [])
            if not own_lines:
                raise ValueError("invoice has no lines")
            good.append({"id": invoice_id, "customer": customer_id, "issued": issued, "due": due,
                         "paid": paid, "lines": [parse_line(r, product_ids) for r in own_lines]})
        except (ValueError, InvalidOperation) as e:
            reason = "not a valid number" if isinstance(e, InvalidOperation) else str(e)
            rejected.append({"InvoiceId": row["InvoiceId"], "Reason": reason})
    for orphan in sorted(set(lines_by_invoice) - set(ids)):
        rejected.append({"InvoiceId": orphan, "Reason": "lines without an invoice"})
    return good, rejected


def status_of(due: date, paid: date | None, run_date: date) -> str:
    return "Paid" if paid else "Overdue" if due < run_date else "Pending"


# ---------------------------------------------------------------- database
class Database:
    """Thin wrapper. SQL Server in production; the tests pass a SQLite connection."""

    def __init__(self, conn, sql_server: bool):
        self.conn, self.sql_server = conn, sql_server
        self.cur = conn.cursor()

    def rows(self, sql, *params):
        return self.cur.execute(sql, params).fetchall()

    def run(self, sql, *params):
        self.cur.execute(sql, params)
        return self.cur.rowcount

    def ensure_log_table(self):
        if self.sql_server:
            self.run("""IF OBJECT_ID('dbo.LoadLog') IS NULL
                CREATE TABLE dbo.LoadLog (
                    LoadId INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LoadLog PRIMARY KEY,
                    RunDate DATE NOT NULL, FinishedAt DATETIME2(0) NOT NULL,
                    Inserted INT NOT NULL, PaymentsApplied INT NOT NULL,
                    StatusChanged INT NOT NULL, Rejected INT NOT NULL)""")
        else:
            self.run("""CREATE TABLE IF NOT EXISTS LoadLog (LoadId INTEGER PRIMARY KEY, RunDate TEXT,
                FinishedAt TEXT, Inserted INT, PaymentsApplied INT, StatusChanged INT, Rejected INT)""")

    def identity_insert(self, on: bool):
        if self.sql_server:                 # keep the ERP's invoice numbers
            self.run(f"SET IDENTITY_INSERT Invoices {'ON' if on else 'OFF'}")


def as_date(value):
    return date.fromisoformat(value) if isinstance(value, str) else value


def load(db: Database, good: list[dict], rejected_count: int, run_date: date) -> dict:
    existing = {r[0]: as_date(r[1]) for r in db.rows("SELECT InvoiceId, PaidDate FROM Invoices")}
    before = db.rows("SELECT COUNT(*) FROM InvoiceDetails")[0][0]
    new = [i for i in good if i["id"] not in existing]

    db.identity_insert(True)
    for i in new:
        db.run("INSERT INTO Invoices (InvoiceId, CustomerId, InvoiceDate, DueDate, PaidDate, Status) "
               "VALUES (?, ?, ?, ?, ?, ?)", i["id"], i["customer"], i["issued"].isoformat(), i["due"].isoformat(),
               i["paid"].isoformat() if i["paid"] else None, status_of(i["due"], i["paid"], run_date))
    db.identity_insert(False)
    for i in new:
        for pid, qty, price, disc, cost in i["lines"]:
            db.run("INSERT INTO InvoiceDetails (InvoiceId, ProductId, Quantity, UnitPrice, DiscountRate, "
                   "UnitCostAtSale) VALUES (?, ?, ?, ?, ?, ?)", i["id"], pid, qty, str(price), str(disc), str(cost))

    payments = 0
    for i in good:
        if i["id"] in existing and i["paid"] and existing[i["id"]] is None:
            payments += db.run("UPDATE Invoices SET PaidDate = ?, Status = 'Paid' "
                               "WHERE InvoiceId = ? AND PaidDate IS NULL", i["paid"].isoformat(), i["id"])

    changed = db.run("UPDATE Invoices SET Status = 'Overdue' "
                     "WHERE Status = 'Pending' AND PaidDate IS NULL AND DueDate < ?", run_date.isoformat())

    # ---- post-load checks: any failure raises, and the caller rolls back ----
    added = db.rows("SELECT COUNT(*) FROM InvoiceDetails")[0][0] - before
    expected = sum(len(i["lines"]) for i in new)
    if added != expected:
        raise LoadError(f"line count check failed: expected {expected}, found {added}")
    checks = {
        "invoice without lines": "SELECT COUNT(*) FROM Invoices i WHERE NOT EXISTS "
                                 "(SELECT 1 FROM InvoiceDetails d WHERE d.InvoiceId = i.InvoiceId)",
        "past-due invoice still Pending (DQ-01)": "SELECT COUNT(*) FROM Invoices WHERE Status = 'Pending' "
                                                  f"AND DueDate < '{run_date.isoformat()}'",
        "paid date and status disagree": "SELECT COUNT(*) FROM Invoices WHERE "
                                         "(Status = 'Paid' AND PaidDate IS NULL) OR "
                                         "(Status <> 'Paid' AND PaidDate IS NOT NULL)",
    }
    for name, sql in checks.items():
        if n := db.rows(sql)[0][0]:
            raise LoadError(f"check failed: {name} ({n} row(s))")

    db.run("INSERT INTO LoadLog (RunDate, FinishedAt, Inserted, PaymentsApplied, StatusChanged, Rejected) "
           "VALUES (?, ?, ?, ?, ?, ?)", run_date.isoformat(), datetime.now().isoformat(timespec="seconds"),
           len(new), payments, changed, rejected_count)
    return {"inserted": len(new), "payments": payments, "status_changed": changed, "rejected": rejected_count}


def run(db: Database, folder: Path, run_date: date, max_reject_pct: float = 10, dry_run: bool = False) -> dict:
    invoices = read_csv(folder / "invoices.csv", INVOICE_COLUMNS)
    lines = read_csv(folder / "invoice_lines.csv", LINE_COLUMNS)
    if not invoices:
        raise LoadError("invoices.csv has no rows")
    try:
        db.ensure_log_table()
        customers = {r[0] for r in db.rows("SELECT CustomerId FROM Customers WHERE IsActive = 1")}
        products = {r[0] for r in db.rows("SELECT ProductId FROM Products")}
        good, rejected = validate(invoices, lines, customers, products, run_date)

        report = folder / "rejected.csv"
        report.unlink(missing_ok=True)
        if rejected:
            with report.open("w", encoding="utf-8-sig", newline="") as f:
                writer = csv.DictWriter(f, ["InvoiceId", "Reason"])
                writer.writeheader()
                writer.writerows(rejected)
        pct = 100 * len(rejected) / len(invoices)
        if pct > max_reject_pct:
            raise LoadError(f"{len(rejected)} rejected for {len(invoices)} invoices ({pct:.0f}%), "
                            f"limit is {max_reject_pct:g}%. See {report}")

        result = load(db, good, len(rejected), run_date)
        db.conn.rollback() if dry_run else db.conn.commit()
        return result
    except Exception:
        db.conn.rollback()
        raise


def main() -> int:
    p = argparse.ArgumentParser(description="Validate and load one day of invoices into CorpPulseDB.")
    p.add_argument("--date", type=date.fromisoformat, default=date.today(), help="day to load (YYYY-MM-DD)")
    p.add_argument("--server", default=r".\SQLEXPRESS")
    p.add_argument("--folder", type=Path, help="default: data/incoming/<date>")
    p.add_argument("--max-reject-pct", type=float, default=10)
    p.add_argument("--dry-run", action="store_true", help="check everything, then roll back")
    a = p.parse_args()

    import pyodbc                            # only needed for a real run
    driver = next((d for d in ("ODBC Driver 18 for SQL Server", "ODBC Driver 17 for SQL Server")
                   if d in pyodbc.drivers()), "SQL Server")
    conn = pyodbc.connect(f"DRIVER={{{driver}}};SERVER={a.server};DATABASE=CorpPulseDB;"
                          "Trusted_Connection=yes;TrustServerCertificate=yes", autocommit=False)
    try:
        r = run(Database(conn, sql_server=True), a.folder or ROOT / "data" / "incoming" / a.date.isoformat(),
                a.date, a.max_reject_pct, a.dry_run)
    except (LoadError, pyodbc.Error) as e:
        print(f"FAILED, nothing loaded: {e}", file=sys.stderr)
        return 1
    finally:
        conn.close()
    print(f"{'DRY RUN' if a.dry_run else 'OK'} {a.date}: {r['inserted']} new invoices, {r['payments']} payments, "
          f"{r['status_changed']} became overdue, {r['rejected']} rejected")
    return 0


if __name__ == "__main__":
    sys.exit(main())
