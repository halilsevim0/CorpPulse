"""
CorpPulse - synthetic test data generator for NovaTech Bilisim A.S.

Output: ../database/02_seed_data.sql  (50 customers, 6 products, 1000 invoices, 1-3 lines each)

Hidden scenarios the analysis layer is expected to surface:
  1. Margin erosion  - "POS Terminal Hardware" has a thin list margin; with Enterprise-level
                       discounts it sells at a loss. Discounts and unit costs also drift upward
                       over the year, so revenue grows while margin shrinks.
  2. Collection risk - A few "slow payer" customers leave many invoices past due (Overdue).
  3. Churn           - Customers 5, 12, 23, 34, 41 have had no invoice in the last 90 days.

Only the standard library is used. A fixed random seed makes the output reproducible.
Run:  python generate_data.py
"""

import random
from datetime import date, timedelta
from pathlib import Path

SEED = 42
REFERENCE_DATE = date(2026, 12, 1)          # same fixed "today" used in every SQL query
PERIOD_START = date(2025, 12, 1)            # last 12 months
PERIOD_DAYS = (REFERENCE_DATE - PERIOD_START).days

N_CUSTOMERS = 50
N_INVOICES = 1000
CHURN_CUSTOMERS = {5, 12, 23, 34, 41}
CHURN_CUTOFF = REFERENCE_DATE - timedelta(days=100)   # churners' last invoice is before this
SLOW_PAYERS = {3, 17, 28, 45}                          # high probability of Overdue

OUTPUT = Path(__file__).resolve().parent.parent / "database" / "02_seed_data.sql"

# (name, category, unit_cost, list_price, (min_qty, max_qty))
PRODUCTS = [
    ("ERP Cloud License",      "Software", 1200.00, 3000.00, (5, 40)),
    ("CRM Suite License",      "Software",  600.00, 1500.00, (5, 50)),
    ("Cybersecurity Suite",    "Software",  900.00, 2200.00, (3, 30)),
    ("Cloud Storage 1TB",      "Service",   180.00,  400.00, (10, 100)),
    ("IT Consulting Hour",     "Service",    55.00,  120.00, (10, 80)),
    ("POS Terminal Hardware",  "Hardware",  850.00, 1000.00, (2, 25)),   # only 15% list margin
]
POS_PRODUCT_ID = 6

INDUSTRIES = ["Retail", "Manufacturing", "Logistics", "Healthcare", "Finance",
              "Energy", "Education", "Hospitality", "Construction", "E-commerce"]
NAME_PREFIX = ["Atlas", "Mavi", "Delta", "Kuzey", "Ege", "Anadolu", "Zirve", "Vega", "Orion",
               "Toros", "Marmara", "Pusula", "Lider", "Yildiz", "Nova", "Kartal", "Beta",
               "Sinerji", "Global", "Inci", "Akdeniz", "Pera", "Simge", "Truva", "Kale"]
NAME_SUFFIX = ["Holding", "Lojistik", "Teknoloji", "Gida", "Enerji", "Insaat", "Saglik",
               "Tekstil", "Otomotiv", "Perakende"]


def sql_str(value: str) -> str:
    return "N'" + value.replace("'", "''") + "'"


def sql_date(d: date | None) -> str:
    return "NULL" if d is None else f"'{d.isoformat()}'"


def build_customers(rng: random.Random):
    customers, used_names = [], set()
    for cid in range(1, N_CUSTOMERS + 1):
        while True:
            name = f"{rng.choice(NAME_PREFIX)} {rng.choice(NAME_SUFFIX)} A.S."
            if name not in used_names:
                used_names.add(name)
                break
        segment = "Enterprise" if rng.random() < 0.3 else "SME"
        created = date(2024, 1, 1) + timedelta(days=rng.randint(0, 690))
        customers.append({"id": cid, "name": name, "segment": segment,
                          "industry": rng.choice(INDUSTRIES), "created": created})
    return customers


def random_invoice_date(rng: random.Random, latest: date) -> date:
    """Later dates are more likely -> revenue trends upward over the year."""
    span = (latest - PERIOD_START).days
    offset = int(span * (rng.random() ** 0.6))
    return PERIOD_START + timedelta(days=min(offset, span))


def build_invoices(rng: random.Random, customers):
    invoices, details = [], []
    # Every customer gets at least a few invoices, the rest are distributed randomly.
    customer_ids = [c["id"] for c in customers] * 4
    customer_ids += [rng.randint(1, N_CUSTOMERS) for _ in range(N_INVOICES - len(customer_ids))]
    rng.shuffle(customer_ids)
    by_id = {c["id"]: c for c in customers}

    raw = []
    for cid in customer_ids:
        latest = CHURN_CUTOFF if cid in CHURN_CUSTOMERS else REFERENCE_DATE - timedelta(days=1)
        raw.append((random_invoice_date(rng, latest), cid))
    raw.sort()   # InvoiceId follows date order, like a real system

    detail_id = 1
    for invoice_id, (inv_date, cid) in enumerate(raw, start=1):
        cust = by_id[cid]
        is_enterprise = cust["segment"] == "Enterprise"
        due = inv_date + timedelta(days=60 if is_enterprise else 30)

        # ---- payment status -------------------------------------------------
        default_prob = 0.45 if cid in SLOW_PAYERS else (0.08 if is_enterprise else 0.12)
        paid_date = None
        if rng.random() >= default_prob:
            paid_date = inv_date + timedelta(days=rng.randint(7, (due - inv_date).days + 25))
            if paid_date >= REFERENCE_DATE:
                paid_date = None
        if paid_date is not None:
            status = "Paid"
        elif due < REFERENCE_DATE:
            status = "Overdue"
        else:
            status = "Pending"
        invoices.append((invoice_id, cid, inv_date, due, paid_date, status))

        # ---- lines ----------------------------------------------------------
        year_progress = (inv_date - PERIOD_START).days / PERIOD_DAYS      # 0.0 -> 1.0
        weights = [1, 1, 1, 1, 1, 0.6 + 2.0 * year_progress]             # POS share grows
        n_lines = rng.randint(1, 3)
        product_ids = set()
        while len(product_ids) < n_lines:
            product_ids.add(rng.choices(range(1, 7), weights=weights)[0])

        for pid in sorted(product_ids):
            _, _, unit_cost, list_price, (qmin, qmax) = PRODUCTS[pid - 1]
            qty = rng.randint(qmin, qmax)
            base_disc = rng.uniform(0.08, 0.20) if is_enterprise else rng.uniform(0.00, 0.10)
            if pid == POS_PRODUCT_ID:
                base_disc += 0.04                           # hardware is pushed with extra discount
            discount = min(round(base_disc + 0.06 * year_progress, 4), 0.35)
            cost_at_sale = round(unit_cost * (1 + 0.05 * year_progress), 2)   # supplier inflation
            details.append((detail_id, invoice_id, pid, qty, list_price, discount, cost_at_sale))
            detail_id += 1

    return invoices, details


def chunks(rows, size=500):     # SQL Server allows at most 1000 rows per VALUES clause
    for i in range(0, len(rows), size):
        yield rows[i:i + size]


def write_sql(customers, invoices, details):
    out = ["/* Generated by scripts/generate_data.py - do not edit by hand. */",
           "USE CorpPulseDB;", "SET NOCOUNT ON;", "GO", "",
           "-- Clear existing data (child tables first) so the script is re-runnable.",
           "DELETE FROM dbo.InvoiceDetails; DELETE FROM dbo.Invoices;",
           "DELETE FROM dbo.Products; DELETE FROM dbo.Customers;", "GO", ""]

    def block(table, columns, rows, fmt):
        out.append(f"SET IDENTITY_INSERT dbo.{table} ON;")
        for part in chunks(rows):
            out.append(f"INSERT INTO dbo.{table} ({columns}) VALUES")
            out.append(",\n".join(fmt(r) for r in part) + ";")
        out.append(f"SET IDENTITY_INSERT dbo.{table} OFF;")
        out.append("GO\n")

    block("Customers", "CustomerId, CompanyName, Segment, Industry, CreatedDate, IsActive", customers,
          lambda c: f"({c['id']}, {sql_str(c['name'])}, '{c['segment']}', {sql_str(c['industry'])}, "
                    f"{sql_date(c['created'])}, 1)")
    block("Products", "ProductId, ProductName, Category, UnitCost, ListPrice",
          list(enumerate(PRODUCTS, start=1)),
          lambda p: f"({p[0]}, {sql_str(p[1][0])}, {sql_str(p[1][1])}, {p[1][2]:.2f}, {p[1][3]:.2f})")
    block("Invoices", "InvoiceId, CustomerId, InvoiceDate, DueDate, PaidDate, Status", invoices,
          lambda i: f"({i[0]}, {i[1]}, {sql_date(i[2])}, {sql_date(i[3])}, {sql_date(i[4])}, '{i[5]}')")
    block("InvoiceDetails",
          "DetailId, InvoiceId, ProductId, Quantity, UnitPrice, DiscountRate, UnitCostAtSale", details,
          lambda d: f"({d[0]}, {d[1]}, {d[2]}, {d[3]}, {d[4]:.2f}, {d[5]:.4f}, {d[6]:.2f})")

    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    OUTPUT.write_text("\n".join(out), encoding="utf-8")


def main():
    rng = random.Random(SEED)
    customers = build_customers(rng)
    invoices, details = build_invoices(rng, customers)
    write_sql(customers, invoices, details)
    statuses = {s: sum(1 for i in invoices if i[5] == s) for s in ("Paid", "Pending", "Overdue")}
    print(f"Wrote {OUTPUT}")
    print(f"customers={len(customers)} products={len(PRODUCTS)} invoices={len(invoices)} "
          f"lines={len(details)} status={statuses}")


if __name__ == "__main__":
    main()
