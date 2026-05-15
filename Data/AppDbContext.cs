using Microsoft.EntityFrameworkCore;
using ScannerP2P.Models;

namespace ScannerP2P.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<MarketSnapshot> MarketSnapshots => Set<MarketSnapshot>();
    public DbSet<P2POffer> P2POffers => Set<P2POffer>();
    public DbSet<Opportunity> Opportunities => Set<Opportunity>();
    public DbSet<Execution> Executions => Set<Execution>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MarketSnapshot>(e =>
        {
            e.HasIndex(x => new { x.Source, x.CollectedAt });
            e.Property(x => x.Price).HasConversion<double>();
        });

        modelBuilder.Entity<P2POffer>(e =>
        {
            e.HasIndex(x => x.CapturedAt);
            e.Property(x => x.Price).HasConversion<double>();
            e.Property(x => x.MinAmount).HasConversion<double>();
            e.Property(x => x.MaxAmount).HasConversion<double>();
            e.Property(x => x.CompletionRate).HasConversion<double>();
        });

        modelBuilder.Entity<Opportunity>(e =>
        {
            e.HasIndex(x => x.DetectedAt);
            e.Property(x => x.BuyPrice).HasConversion<double>();
            e.Property(x => x.SellPrice).HasConversion<double>();
            e.Property(x => x.SpreadPercent).HasConversion<double>();
            e.Property(x => x.EstimatedProfitBRL).HasConversion<double>();
            e.Property(x => x.MaxVolumeBRL).HasConversion<double>();
            e.Property(x => x.MerchantCompletionRate).HasConversion<double?>();
        });

        modelBuilder.Entity<Execution>(e =>
        {
            e.HasIndex(x => x.StartedAt);
            e.Property(x => x.State).HasConversion<string>();
            e.Property(x => x.SpotPriceAtStart).HasConversion<double>();
            e.Property(x => x.P2PPriceAtStart).HasConversion<double>();
            e.Property(x => x.ExpectedSpreadPercent).HasConversion<double>();
            e.Property(x => x.ExpectedProfitBRL).HasConversion<double>();
            e.Property(x => x.CapitalBRL).HasConversion<double>();
            e.Property(x => x.BuyPriceExecuted).HasConversion<double?>();
            e.Property(x => x.QtyUsdtBought).HasConversion<double?>();
            e.Property(x => x.BuyFeeBRL).HasConversion<double?>();
            e.Property(x => x.WithdrawFeeUsdt).HasConversion<double?>();
            e.Property(x => x.ActualP2PPrice).HasConversion<double?>();
            e.Property(x => x.ActualProfitBRL).HasConversion<double?>();
            e.Property(x => x.SellPriceExecuted).HasConversion<double?>();
            e.Property(x => x.SellFeeBRL).HasConversion<double?>();
            e.Property(x => x.SellRevenueBRL).HasConversion<double?>();
        });
    }
}
