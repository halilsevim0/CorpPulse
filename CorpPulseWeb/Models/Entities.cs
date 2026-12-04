namespace CorpPulseWeb.Models;

// Writable entities for the four base tables (database/01_create_tables.sql).
// The schema is owned by the SQL scripts, not by EF migrations: these classes
// are mapped onto existing tables (database-first), with the same names and types.
// Business rules that the database enforces (CHECK constraints) are ALSO checked
// in the controllers, so the user gets a readable message instead of a SQL error.

public static class Segments
{
    public const string Enterprise = "Enterprise";
    public const string Sme = "SME";
    public static readonly string[] All = [Enterprise, Sme];

    // Payment terms by segment, same as the data generator: Enterprise 60 days, SME 30 days.
    public static int PaymentTermDays(string segment) => segment == Enterprise ? 60 : 30;
}

public static class InvoiceStatuses
{
    public const string Pending = "Pending";
    public const string Overdue = "Overdue";
    public const string Paid = "Paid";

    public static string Label(string status) => status switch
    {
        Pending => "Vadesi gelmedi",
        Overdue => "Vadesi geçti",
        Paid => "Ödendi",
        _ => status
    };
}

public class Customer
{
    public int CustomerId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string Segment { get; set; } = Segments.Sme;
    public string Industry { get; set; } = string.Empty;
    public DateTime CreatedDate { get; set; }
    public bool IsActive { get; set; } = true;

    public List<Invoice> Invoices { get; set; } = new();
}

public class Product
{
    public int ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public decimal UnitCost { get; set; }
    public decimal ListPrice { get; set; }
}

public class Invoice
{
    public int InvoiceId { get; set; }
    public int CustomerId { get; set; }
    public DateTime InvoiceDate { get; set; }
    public DateTime DueDate { get; set; }
    public DateTime? PaidDate { get; set; }               // NULL = not paid (CK_Invoices_PaidConsistency)
    public string Status { get; set; } = InvoiceStatuses.Pending;

    public Customer? Customer { get; set; }
    public List<InvoiceDetail> Details { get; set; } = new();

    public decimal NetAmount => Details.Sum(d => d.NetRevenue);
}

public class InvoiceDetail
{
    public int DetailId { get; set; }
    public int InvoiceId { get; set; }
    public int ProductId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountRate { get; set; }               // 0.15 = 15%
    public decimal UnitCostAtSale { get; set; }             // cost snapshot taken when the invoice is saved

    public Invoice? Invoice { get; set; }
    public Product? Product { get; set; }

    // Same line math as the SQL views.
    public decimal NetRevenue => Quantity * UnitPrice * (1 - DiscountRate);
    public decimal NetProfit => NetRevenue - Quantity * UnitCostAtSale;
}
