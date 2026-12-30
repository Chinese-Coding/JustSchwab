using System.Globalization;
using JustSchwab.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace JustSchwab.Data;

/// <summary>最新报价，更新时间保留原始 UTC 文本。</summary>
internal record Quote(string Symbol, decimal Price, string QuoteTime);

/// <summary>估值日收盘价。</summary>
internal record ClosingPrice(string Symbol, DateOnly Day, decimal Price, string Source);

/// <summary>手动指定的证券类别。</summary>
internal record Category(string Symbol, string Kind);

/// <summary>每次操作使用独立上下文，复用 Store 的连接和事务，避免缓存其他窗口已修改的记录。</summary>
internal sealed class LedgerContext : DbContext
{
    public DbSet<Trade> Trades => Set<Trade>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<ClosingPrice> Closes => Set<ClosingPrice>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();

    /// <summary>查询返回只读快照，只有显式添加的实体需要跟踪。</summary>
    public LedgerContext(SqliteConnection connection, SqliteTransaction? transaction = null)
        : base(new DbContextOptionsBuilder<LedgerContext>()
            .UseSqlite(connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options)
    {
        if (transaction != null)
        {
            Database.UseTransaction(transaction);
        }
    }

    /// <summary>映射 Schema.sql 的既有表，沿用 SQLite 的 decimal 文本和整数美分存储。</summary>
    protected override void OnModelCreating(ModelBuilder model)
    {
        var trades = model.Entity<Trade>();
        trades.ToTable("trades");
        trades.Property<string?>("update_time");
        trades.Property(t => t.Added).HasColumnName("insert_time").HasConversion(
            time => Store.UtcText(time!.Value),
            text => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture));

        model.Entity<Quote>().ToTable("quotes").HasKey(q => q.Symbol);
        model.Entity<Quote>().Property(q => q.QuoteTime).HasColumnName("quote_time");
        model.Entity<ClosingPrice>().ToTable("closes").HasKey(c => new { c.Symbol, c.Day });
        model.Entity<Category>().ToTable("categories").HasKey(c => c.Symbol);

        var audit = model.Entity<AuditEntry>();
        audit.ToTable("audit");
        audit.Property<long>("id");
        audit.HasKey("id");
        audit.Property(a => a.AtUtc).HasColumnName("insert_time").HasConversion(
            time => Store.UtcText(time),
            text => DateTime.Parse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));
    }
}
