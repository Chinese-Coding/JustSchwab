using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JustSchwab.Tests;

public class StoreTests
{
    [Fact]
    public void ImportAndManualEntryPreserveSourceQuantityAndQuotes()
    {
        using var db = new Store(":memory:");
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                                    Date,Action,Symbol,Quantity,Price,Amount
                                    02/05/2026,Cash Dividend,ABC,,,$1.00
                                    01/05/2026,Buy,ABC,0.125,$20.00,-$2.50
                                    01/01/2026,Wire Received,,,,$10.00
                                    """);
            var imported = Trade.Read(path);
            db.Save([], imported);
            var saved = db.Load();
            Assert.All(saved, t =>
            {
                Assert.NotNull(t.Added);
                Assert.Equal("CSV", t.Source);
            });
            Assert.Empty(Trade.NewRows(saved, imported.TakeLast(2)));
            var manual = saved[1] with { Source = "手记", Day = new DateOnly(2026, 3, 5) };
            db.Save(saved, [manual], prices: new Dictionary<string, decimal> { ["ABC"] = 35.4567m });
            var book = new Book(db.Load());
            Assert.Equal(0.25m, book.assets["ABC"].qty);
            Assert.Equal(6m, book.cash);
            Assert.Equal(10m, book.net);
            Assert.Equal(1m, book.income);
            Assert.Equal(book.income, book.distributions.Sum(t => t.Cash));
            Assert.Equal("手记", db.Load().Last().Source);
            Assert.Equal(35.4567m, db.Prices()["ABC"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportReadsFeesAndBackfillsMissingOnes()
    {
        using var db = new Store(":memory:");
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                                    Date,Action,Symbol,Quantity,Price,Fees & Comm,Amount
                                    01/06/2026,Buy,ABC,1,$10.00,,-$10.00
                                    01/05/2026,Buy,ABC,1,$10.00,$0.65,-$10.65
                                    """);
            var imported = Trade.Read(path);
            Assert.Equal([65L, 0L], imported.Select(t => t.Fee!.Value));

            db.Save([], [imported[0] with { Fee = null }]);
            var saved = db.Load();
            var fees = Trade.FeeUpdates(saved, imported);
            db.Save(saved, Trade.NewRows(saved, imported), fees: fees);

            Assert.Equal([65L, 0L], db.Load().Select(t => t.Fee!.Value));
            Assert.Empty(Trade.FeeUpdates(db.Load(), imported));
            Assert.Contains(db.Audit(), a => a.Action == "修改交易" && a.Detail.Contains("手续费 0.65"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OldLedgerIsBackedUpAndUpgradedAndOldBackupRestores()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var ledger = Path.Combine(folder, "ledger.sqlite");
            var trade = new Trade(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");
            using (var db = new Store(ledger))
            {
                db.Save([], [trade]);
            }

            // 去掉 fee 列和引用它的触发器，模拟旧版账本。
            using (var raw = new SqliteConnection($"Data Source={ledger};Pooling=False"))
            {
                raw.Open();
                using var c = raw.CreateCommand();
                c.CommandText = "DROP TRIGGER trade_added; DROP TRIGGER trade_changed; " +
                                "DROP TRIGGER trade_deleted; ALTER TABLE trades DROP COLUMN fee";
                c.ExecuteNonQuery();
            }

            using var upgraded = new Store(ledger);
            var backup = Assert.Single(Directory.GetFiles(Path.Combine(folder, "backups"), "升级前-*.sqlite"));
            var rows = upgraded.Load();
            Assert.Null(Assert.Single(rows).Fee);
            upgraded.Save(rows, [trade with { Fee = 65 }]);
            Assert.Contains(upgraded.Audit(), a => a.Detail.Contains("手续费 0.65"));

            upgraded.Restore(backup, upgraded.Load());
            Assert.Null(Assert.Single(upgraded.Load()).Fee);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void StoredTimesAreUtcTextEndingInZ()
    {
        var path = Path.GetTempFileName();
        try
        {
            var trade = new Trade(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");
            using (var db = new Store(path))
            {
                db.Save([], [trade], prices: new Dictionary<string, decimal> { ["ABC"] = 1 });
            }

            using var raw = new SqliteConnection($"Data Source={path};Pooling=False");
            raw.Open();
            using var c = raw.CreateCommand();
            c.CommandText = "SELECT added_utc FROM trades UNION ALL SELECT updated FROM quotes " +
                            "UNION ALL SELECT at FROM audit";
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
        using var db = new Store(":memory:");
        var trade = new Trade(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");
        db.Save([], [trade]);
        var before = db.Load();
        var invalid = trade with { Action = "Sell", Qty = 3, Cents = 3000 };
        Assert.Throws<FormatException>(() => db.Save(before, [trade, invalid]));
        Assert.Equal(before, db.Load());
    }
}
