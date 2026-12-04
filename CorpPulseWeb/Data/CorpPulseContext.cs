using CorpPulseWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Data;

public class CorpPulseContext : DbContext
{
    public CorpPulseContext(DbContextOptions<CorpPulseContext> options) : base(options) { }

    // ---- Analysis views (read-only)
    public DbSet<ProfitabilityItem> Profitability => Set<ProfitabilityItem>();
    public DbSet<OverdueItem> OverdueReceivables => Set<OverdueItem>();
    public DbSet<ChurnItem> ChurnRisks => Set<ChurnItem>();

    // ---- Base tables (data entry)
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceDetail> InvoiceDetails => Set<InvoiceDetail>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // ToView (not ToTable): tells EF these are database views it must never
        // try to create or migrate - the SQL scripts own the schema.
        modelBuilder.Entity<ProfitabilityItem>().ToView("vw_ProfitabilityAnalysis");
        modelBuilder.Entity<OverdueItem>().ToView("vw_OverdueReceivables");
        modelBuilder.Entity<ChurnItem>().ToView("vw_CustomerChurnRisk");

        // Explicit precision avoids EF's "no store type specified for decimal" warnings.
        modelBuilder.Entity<ProfitabilityItem>(e =>
        {
            e.Property(p => p.NetRevenue).HasPrecision(18, 2);
            e.Property(p => p.NetProfit).HasPrecision(18, 2);
            e.Property(p => p.ProfitMarginPercent).HasPrecision(9, 2);
        });
        modelBuilder.Entity<OverdueItem>().Property(p => p.TotalOverdueAmount).HasPrecision(18, 2);
        modelBuilder.Entity<ChurnItem>().Property(p => p.TotalRevenueGenerated).HasPrecision(18, 2);

        // Base tables: names, lengths and types mirror database/01_create_tables.sql.
        // DATE columns are mapped explicitly; EF's default for DateTime is datetime2.
        modelBuilder.Entity<Customer>(e =>
        {
            e.ToTable("Customers");
            e.Property(c => c.CompanyName).HasMaxLength(150);
            e.Property(c => c.Segment).HasMaxLength(20).IsUnicode(false);
            e.Property(c => c.Industry).HasMaxLength(50);
            e.Property(c => c.CreatedDate).HasColumnType("date");
        });

        modelBuilder.Entity<Product>(e =>
        {
            e.ToTable("Products");
            e.Property(p => p.ProductName).HasMaxLength(100);
            e.Property(p => p.Category).HasMaxLength(50);
            e.Property(p => p.UnitCost).HasPrecision(18, 2);
            e.Property(p => p.ListPrice).HasPrecision(18, 2);
        });

        modelBuilder.Entity<Invoice>(e =>
        {
            e.ToTable("Invoices");
            e.Property(i => i.InvoiceDate).HasColumnType("date");
            e.Property(i => i.DueDate).HasColumnType("date");
            e.Property(i => i.PaidDate).HasColumnType("date");
            e.Property(i => i.Status).HasMaxLength(10).IsUnicode(false);
            e.HasOne(i => i.Customer).WithMany(c => c.Invoices).HasForeignKey(i => i.CustomerId);
            e.Ignore(i => i.NetAmount);
        });

        modelBuilder.Entity<InvoiceDetail>(e =>
        {
            e.ToTable("InvoiceDetails");
            e.HasKey(d => d.DetailId);
            e.Property(d => d.UnitPrice).HasPrecision(18, 2);
            e.Property(d => d.DiscountRate).HasPrecision(5, 4);
            e.Property(d => d.UnitCostAtSale).HasPrecision(18, 2);
            e.HasOne(d => d.Invoice).WithMany(i => i.Details).HasForeignKey(d => d.InvoiceId);
            e.HasOne(d => d.Product).WithMany().HasForeignKey(d => d.ProductId);
            e.Ignore(d => d.NetRevenue);
            e.Ignore(d => d.NetProfit);
        });
    }
}
