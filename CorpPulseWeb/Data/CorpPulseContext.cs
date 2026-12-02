using CorpPulseWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace CorpPulseWeb.Data;

public class CorpPulseContext : DbContext
{
    public CorpPulseContext(DbContextOptions<CorpPulseContext> options) : base(options) { }

    public DbSet<ProfitabilityItem> Profitability => Set<ProfitabilityItem>();
    public DbSet<OverdueItem> OverdueReceivables => Set<OverdueItem>();
    public DbSet<ChurnItem> ChurnRisks => Set<ChurnItem>();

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
    }
}
