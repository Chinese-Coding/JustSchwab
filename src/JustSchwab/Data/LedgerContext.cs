using System.Globalization;
using JustSchwab.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace JustSchwab.Data;

/// <summary>最新报价，更新时间保留原始 UTC 文本。</summary>
internal record Quote(string Symbol, decimal Price, string QuoteTime,
    DateTimeOffset InsertTime, DateTimeOffset UpdateTime);

/// <summary>估值日收盘价。</summary>
internal record ClosingPrice(string Symbol, DateOnly Day, decimal Price, string Source,
    DateTimeOffset InsertTime, DateTimeOffset UpdateTime);

/// <summary>手动指定的证券类别。</summary>
internal record Category(string Symbol, string Kind,
    DateTimeOffset InsertTime, DateTimeOffset UpdateTime);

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
        var utc = new ValueConverter<DateTimeOffset, string>(
            time => Store.FormatUtcTime(time),
            text => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal));

        var trades = model.Entity<Trade>();
        trades.ToTable("trades");
        trades.Property(t => t.TradeDate).HasColumnName("day");
        trades.Property(t => t.Quantity).HasColumnName("qty");
        trades.Property(t => t.NetAmountInCents).HasColumnName("cents");
        trades.Property(t => t.FeeInCents).HasColumnName("fee");
        trades.Property(t => t.InsertTime).HasColumnName("insert_time").HasConversion(utc);
        trades.Property(t => t.UpdateTime).HasColumnName("update_time").HasConversion(utc);

        var quotes = model.Entity<Quote>();
        quotes.ToTable("quotes").HasKey(q => q.Symbol);
        quotes.Property(q => q.QuoteTime).HasColumnName("quote_time");
        quotes.Property(q => q.InsertTime).HasColumnName("insert_time").HasConversion(utc);
        quotes.Property(q => q.UpdateTime).HasColumnName("update_time").HasConversion(utc);

        var closes = model.Entity<ClosingPrice>();
        closes.ToTable("closes").HasKey(c => new { c.Symbol, c.Day });
        closes.Property(c => c.InsertTime).HasColumnName("insert_time").HasConversion(utc);
        closes.Property(c => c.UpdateTime).HasColumnName("update_time").HasConversion(utc);

        var categories = model.Entity<Category>();
        categories.ToTable("categories").HasKey(c => c.Symbol);
        categories.Property(c => c.InsertTime).HasColumnName("insert_time").HasConversion(utc);
        categories.Property(c => c.UpdateTime).HasColumnName("update_time").HasConversion(utc);

        var audit = model.Entity<AuditEntry>();
        audit.ToTable("audit");
        audit.Property(a => a.InsertTime).HasColumnName("insert_time").HasConversion(utc);
    }
}
