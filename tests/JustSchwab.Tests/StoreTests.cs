using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JustSchwab.Tests;

public class StoreTests
{
    [Fact]
    public void EverySqliteColumnMapsToARecordProperty()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var store = TestServices.OpenStore(path);
            using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            using var context = new LedgerContext(connection);
            foreach (var entity in context.Model.GetEntityTypes())
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT name FROM pragma_table_info($table)";
                command.Parameters.AddWithValue("$table", entity.GetTableName());
                using var reader = command.ExecuteReader();
                var columns = new List<string>();
                while (reader.Read())
                {
                    columns.Add(reader.GetString(0));
                }

                var properties = entity.GetProperties().ToList();
                Assert.All(properties, property => Assert.NotNull(property.PropertyInfo));
                Assert.Equal(columns.Order(), properties.Select(p => p.GetColumnName().ToLowerInvariant()).Order());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportAndManualEntryPreserveSourceQuantityAndQuotes()
    {
        using var ledger = new TempLedger();
        using var db = TestServices.OpenStore(ledger.FileName);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                                    Date,Action,Symbol,Quantity,Price,Amount
                                    02/05/2026,Cash Dividend,ABC,,,$1.00
                                    01/05/2026,Buy,ABC,0.125,$20.00,-$2.50
                                    01/01/2026,Wire Received,,,,$10.00
                                    """);
            var imported = TradeImporter.ReadFromFile(path);
            db.Save(imported);
            var saved = db.Load();
            Assert.All(saved, t =>
            {
                Assert.NotEqual(default, t.InsertTime);
                Assert.Equal(t.InsertTime, t.UpdateTime);
                Assert.Equal("CSV", t.Source);
            });
            Assert.Empty(TradeMatcher.FindNewTrades(saved, imported.TakeLast(2)));
            var manual = saved[1] with { Source = "手记", TradeDate = new DateOnly(2026, 3, 5) };
            db.Save([manual], prices: new Dictionary<string, decimal> { ["ABC"] = 35.4567m });
            var book = new Book(db.Load());
            Assert.Equal(0.25m, book.Assets["ABC"].Quantity);
            Assert.Equal(6m, book.Cash);
            Assert.Equal(10m, book.NetDeposits);
            Assert.Equal(1m, book.Income);
            Assert.Equal(book.Income, book.Distributions.Sum(t => t.NetAmountInDollars));
            Assert.Equal("手记", db.Load().Last().Source);
            Assert.Equal(35.4567m, db.GetLatestPrices()["ABC"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportReadsFeesAndBackfillsMissingOnes()
    {
        using var ledger = new TempLedger();
        using var db = TestServices.OpenStore(ledger.FileName);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                                    Date,Action,Symbol,Quantity,Price,Fees & Comm,Amount
                                    01/06/2026,Buy,ABC,1,$10.00,,-$10.00
                                    01/05/2026,Buy,ABC,1,$10.00,$0.65,-$10.65
                                    """);
            var imported = TradeImporter.ReadFromFile(path);
            Assert.Equal([65L, 0L], imported.Select(t => t.FeeInCents!.Value));

            db.Save([imported[0] with { FeeInCents = null }]);
            var saved = db.Load();
            var fees = TradeMatcher.FindFeeUpdates(saved, imported);
            db.Save(TradeMatcher.FindNewTrades(saved, imported), fees: fees);

            Assert.Equal([65L, 0L], db.Load().Select(t => t.FeeInCents!.Value));
            Assert.Empty(TradeMatcher.FindFeeUpdates(db.Load(), imported));
            Assert.Contains(db.GetAuditEntries(), a => a.Action == "修改交易" && a.Detail.Contains("手续费 0.65"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void StoredTimesAreUtcTextEndingInZ()
    {
        var path = Path.GetTempFileName();
        try
        {
            var trade = new Trade(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");
            using (var db = TestServices.OpenStore(path))
            {
                db.Save([trade], prices: new Dictionary<string, decimal> { ["ABC"] = 1 });
            }

            using var raw = new SqliteConnection($"Data Source={path};Pooling=False");
            raw.Open();
            using var c = raw.CreateCommand();
            c.CommandText = "SELECT insert_time FROM trades UNION ALL SELECT quote_time FROM quotes " +
                            "UNION ALL SELECT insert_time FROM audit";
            using var r = c.ExecuteReader();
            var count = 0;
            while (r.Read())
            {
                Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}Z$", r.GetString(0));
                count++;
            }

            Assert.Equal(4, count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OversellingRollsBackEntireBatch()
    {
        using var ledger = new TempLedger();
        using var db = TestServices.OpenStore(ledger.FileName);
        var trade = new Trade(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");
        db.Save([trade]);
        var before = db.Load();
        var invalid = trade with { Action = "Sell", Quantity = 3, NetAmountInCents = 3000 };
        Assert.Throws<FormatException>(() => db.Save([trade, invalid]));
        Assert.Equal(before, db.Load());
    }

    [Fact]
    public void UpsertingQuotesAndCategoriesOnlyAuditsChanges()
    {
        using var ledger = new TempLedger();
        using var db = TestServices.OpenStore(ledger.FileName);
        var prices = new Dictionary<string, decimal> { ["ABC"] = 12.34567890123456789m };
        db.Save([], prices: prices);
        db.Save([], prices: prices);
        Assert.Equal(prices, db.GetLatestPrices());
        db.SetCategory("ABC", "基金");
        db.SetCategory("ABC", "基金");
        db.SetCategory("ABC", "股票");
        db.SetCategory("ABC", "自动识别");

        var audit = db.GetAuditEntries();
        Assert.Equal(["新增报价", "新增分类", "修改分类", "删除分类"],
            audit.OrderBy(a => a.Id).Select(a => a.Action));
        Assert.Equal("ABC 基金 → 股票", audit.Single(a => a.Action == "修改分类").Detail);
        Assert.Equal("删除分类", Assert.Single(db.GetAuditEntries(1)).Action);
        Assert.All(audit, a =>
        {
            Assert.True(a.Id > 0);
            Assert.Equal(TimeSpan.Zero, a.InsertTime.Offset);
        });
    }

    [Fact]
    public void LedgerLockRejectsSecondInstanceUntilReleased()
    {
        using var ledger = new TempLedger();
        using var other = new TempLedger();
        using (Program.LockLedger(ledger.FileName))
        {
            using var independent = Program.LockLedger(other.FileName);
            Assert.Throws<IOException>(() => Program.LockLedger(ledger.FileName));
        }

        using var reopened = Program.LockLedger(ledger.FileName);
    }

    [Fact]
    public void RemoveTradeById()
    {
        using var ledger = new TempLedger();
        using var db = TestServices.OpenStore(ledger.FileName);
        var trade = new Trade(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");
        db.Save([trade]);
        db.Save([], remove: Assert.Single(db.Load()).Id);
        Assert.Empty(db.Load());
    }

    [Fact]
    public void UndoKeepsManualEntriesAndClearPreservesQuotes()
    {
        using var ledger = new TempLedger();
        using var db = TestServices.OpenStore(ledger.FileName);
        var trade = new Trade(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "JSON");
        db.Save([trade, trade, trade with { Source = "手记" }],
            prices: new Dictionary<string, decimal> { ["ABC"] = 10 });
        db.UndoImport(db.Load());
        Assert.Equal("手记", Assert.Single(db.Load()).Source);
        db.Clear(db.Load());
        Assert.Empty(db.Load());
        Assert.Equal(10, db.GetLatestPrices()["ABC"]);
    }
}
