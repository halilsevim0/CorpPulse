"""Tests for scripts/daily_load.py. Standard library only: they run on an in-memory SQLite copy of the
seed data, so no SQL Server is needed.   Run:  python -m unittest discover tests"""

import re
import shutil
import sqlite3
import sys
import tempfile
import unittest
from datetime import date
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "scripts"))
from daily_load import Database, LoadError, run  # noqa: E402

DAY = date(2026, 12, 1)
SAMPLE = ROOT / "data" / "incoming" / "2026-12-01"
SCHEMA = """
CREATE TABLE Customers (CustomerId INTEGER PRIMARY KEY, CompanyName, Segment, Industry, CreatedDate, IsActive);
CREATE TABLE Products (ProductId INTEGER PRIMARY KEY, ProductName, Category, UnitCost, ListPrice);
CREATE TABLE Invoices (InvoiceId INTEGER PRIMARY KEY, CustomerId, InvoiceDate, DueDate, PaidDate, Status);
CREATE TABLE InvoiceDetails (DetailId INTEGER PRIMARY KEY, InvoiceId, ProductId, Quantity, UnitPrice,
                             DiscountRate, UnitCostAtSale);
"""


def seeded_connection():
    conn = sqlite3.connect(":memory:")
    conn.executescript(SCHEMA)
    sql = (ROOT / "database" / "02_seed_data.sql").read_text(encoding="utf-8-sig")
    for statement in re.findall(r"INSERT INTO dbo\..*?;", sql, re.S):
        conn.execute(statement.replace("dbo.", "", 1).replace("N'", "'"))
    conn.commit()
    return conn


class DailyLoadTests(unittest.TestCase):
    def setUp(self):
        self.conn = seeded_connection()
        self.db = Database(self.conn, sql_server=False)
        self.tmp = tempfile.TemporaryDirectory()
        self.folder = Path(self.tmp.name)
        for name in ("invoices.csv", "invoice_lines.csv"):
            shutil.copy(SAMPLE / name, self.folder)

    def tearDown(self):
        self.conn.close()
        self.tmp.cleanup()

    def count(self, table, where="1=1"):
        return self.conn.execute(f"SELECT COUNT(*) FROM {table} WHERE {where}").fetchone()[0]

    def edit(self, name, old, new):
        path = self.folder / name
        text = path.read_text(encoding="utf-8")
        self.assertIn(old, text)
        path.write_text(text.replace(old, new, 1), encoding="utf-8")

    def test_sample_day(self):
        result = run(self.db, self.folder, DAY)
        self.assertEqual(result, {"inserted": 9, "payments": 2, "status_changed": 0, "rejected": 1})
        self.assertEqual(self.count("Invoices"), 1009)
        self.assertEqual(self.count("LoadLog"), 1)
        self.assertIn("1007,discount must be between 0 and 1", (self.folder / "rejected.csv").read_text("utf-8-sig"))

    def test_second_run_changes_nothing(self):
        run(self.db, self.folder, DAY)
        lines = self.count("InvoiceDetails")
        again = run(self.db, self.folder, DAY)
        self.assertEqual((again["inserted"], again["payments"], again["status_changed"]), (0, 0, 0))
        self.assertEqual(self.count("InvoiceDetails"), lines)

    def test_past_due_invoices_become_overdue(self):
        pending = self.count("Invoices", "Status = 'Pending' AND DueDate < '2026-12-15'")
        self.assertGreater(pending, 0)
        paid_now = 1                         # the sample pays one of them
        result = run(self.db, self.folder, date(2026, 12, 15))
        self.assertEqual(result["status_changed"], pending - paid_now)
        self.assertEqual(self.count("Invoices", "Status = 'Pending' AND DueDate < '2026-12-15'"), 0)

    def test_too_many_rejects_loads_nothing(self):
        with self.assertRaises(LoadError):
            run(self.db, self.folder, DAY, max_reject_pct=5)
        self.assertEqual(self.count("Invoices"), 1000)

    def test_dry_run_loads_nothing(self):
        self.assertEqual(run(self.db, self.folder, DAY, dry_run=True)["inserted"], 9)
        self.assertEqual(self.count("Invoices"), 1000)

    def test_failed_check_rolls_everything_back(self):
        self.conn.execute("INSERT INTO Invoices VALUES (5000, 1, '2026-11-01', '2026-12-31', NULL, 'Pending')")
        self.conn.commit()                   # an invoice without lines, already in the database
        with self.assertRaises(LoadError):
            run(self.db, self.folder, DAY)
        self.assertEqual(self.count("Invoices"), 1001)
        self.assertEqual(self.count("Invoices", "InvoiceId BETWEEN 1001 AND 1010"), 0)

    def test_bad_rows_are_rejected(self):
        self.edit("invoices.csv", "\n1001,", "\n1001,9")          # customer number that does not exist
        self.edit("invoices.csv", "\n1002,", "\n1003,")           # the same invoice number twice
        run(self.db, self.folder, DAY, max_reject_pct=100)
        report = (self.folder / "rejected.csv").read_text("utf-8-sig")
        for reason in ("unknown customer", "more than once", "lines without an invoice"):
            self.assertIn(reason, report)

    def test_missing_file_or_column(self):
        self.edit("invoices.csv", "DueDate", "Due")
        with self.assertRaisesRegex(LoadError, "DueDate"):
            run(self.db, self.folder, DAY)
        (self.folder / "invoices.csv").unlink()
        with self.assertRaisesRegex(LoadError, "not found"):
            run(self.db, self.folder, DAY)


if __name__ == "__main__":
    unittest.main()
