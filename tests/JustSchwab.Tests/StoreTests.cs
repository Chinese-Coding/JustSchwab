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
