using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.Views;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JustSchwab.Tests;

public sealed class DataToolsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("justschwab").FullName;
    private static readonly Trade Buy = new(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");

    private string At(string name)
    {
        return Path.Combine(_folder, name);
    }

    public void Dispose()
    {
        Directory.Delete(_folder, true);
    }

    private void Sql(string file, string sql)
    {
        using var db = new SqliteConnection($"Data Source={At(file)};Pooling=False");
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    [Fact]
    public void DirectDatabaseEditsAreAuditedAndHistoryCannotBeRewritten()
    {
        using var db = new Store(At("a.sqlite"));
        db.Save([], [Buy]);
        Sql("a.sqlite", "UPDATE trades SET cents=-900");
        var change = db.Audit().First();
        Assert.Equal("修改交易", change.Action);
        Assert.Contains("-10.00", change.Detail);
        Assert.Contains("-9.00", change.Detail);
        Assert.Throws<SqliteException>(() => Sql("a.sqlite", "DELETE FROM audit"));
        Assert.Throws<SqliteException>(() => Sql("a.sqlite", "UPDATE audit SET detail=''"));
    }

    [Fact]
    public void UnchangedQuoteIsNotAuditedAgain()
    {
        using var db = new Store(":memory:");
        db.Save([], [], prices: new Dictionary<string, decimal> { ["ABC"] = 1 });
        db.Save([], [], prices: new Dictionary<string, decimal> { ["ABC"] = 1 });
        Assert.Single(db.Audit());
        db.Save([], [], prices: new Dictionary<string, decimal> { ["ABC"] = 2 });
        Assert.Contains("原值", db.Audit().First().Detail);
    }

    [Fact]
    public void ClearBacksUpFirstKeepsSettingsAndCanBeRestored()
    {
        using var db = new Store(At("a.sqlite"));
        db.Save([], [Buy], prices: new Dictionary<string, decimal> { ["ABC"] = 12 });
        db.SetCategory("ABC", "基金");
        var before = db.Load();

        var backup = db.Clear(before);

        Assert.Empty(db.Load());
        Assert.Equal(12m, db.Prices()["ABC"]);
        Assert.Equal(1, Store.Inspect(backup));
        db.Restore(backup, []);
        Assert.Equal(before, db.Load());
        var actions = db.Audit().Select(e => e.Action).ToList();
        Assert.Contains("清空交易", actions);
        Assert.Contains("从备份恢复", actions);
        Assert.Contains("删除交易", actions);
    }

    [Fact]
    public void ExportMovesLedgerAndHistoryToAnotherComputerWithoutDuplicates()
    {
        using var source = new Store(At("a.sqlite"));
        source.Save([], [Buy]);
        source.SetCategory("ABC", "基金");
        source.Export(At("export.sqlite"));
        using var target = new Store(At("b.sqlite"));

        target.Restore(At("export.sqlite"), []);
        target.Restore(At("export.sqlite"), target.Load());

        Assert.Equal(source.Load(), target.Load());
        Assert.Single(target.Audit(), e => e.Action == "设置分类" && !e.Detail.Contains("原值") &&
                                           e.AtUtc == source.Audit().Single(s => s.Action == "设置分类").AtUtc);
        var book = new Book(target.Load());
        target.ApplyCategories(book);
        Assert.Equal("基金", book.assets["ABC"].kind);
    }

    [Fact]
    public void UndoImportRemovesOnlyTheLatestBatch()
    {
        using var db = new Store(At("a.sqlite"));
        var imported = Buy with { Source = "CSV" };
        db.Save([], [imported]);
        Sql("a.sqlite", "UPDATE trades SET added_utc=strftime('%Y-%m-%d %H:%M:%fZ',added_utc,'-60 seconds')");
        db.Save(db.Load(), [imported with { Symbol = "XYZ" }, imported with { Symbol = "DEF" }]);
        db.Save(db.Load(), [Buy]);

        var backup = db.UndoImport(db.Load());

        Assert.Equal(["ABC", "ABC"], db.Load().Select(t => t.Symbol));
        Assert.Equal(4, Store.Inspect(backup));
        Assert.Contains(db.Audit(), e => e.Action == "撤销导入");
        db.UndoImport(db.Load());
        Assert.Equal("手记", Assert.Single(db.Load()).Source);
        Assert.Throws<Exception>(() => db.UndoImport(db.Load()));
    }

    [Fact]
    public void UndoImportIsRejectedWhenLaterTradesDependOnIt()
    {
        using var db = new Store(At("a.sqlite"));
        db.Save([], [Buy with { Source = "CSV" }]);
        db.Save(db.Load(), [Buy with { Action = "Sell", Cents = 1000 }]);
        var before = db.Load();

        var error = Assert.Throws<Exception>(() => db.UndoImport(before));

        Assert.StartsWith("无法撤销", error.Message);
        Assert.Equal(before, db.Load());
        Assert.False(Directory.Exists(At("backups")));
    }

    [Fact]
    public void RestoreRejectsOtherFilesAndKeepsLedger()
    {
        using var db = new Store(At("a.sqlite"));
        db.Save([], [Buy]);
        var before = db.Load();
        File.WriteAllText(At("text.sqlite"), "not a database");
        Sql("other.sqlite", "CREATE TABLE t(x)");

        Assert.ThrowsAny<Exception>(() => db.Restore(At("text.sqlite"), before));
        Assert.ThrowsAny<Exception>(() => db.Restore(At("other.sqlite"), before));
        Assert.Throws<Exception>(() => db.Export(At("a.sqlite")));
        Assert.Equal(before, db.Load());
    }

    [Fact]
    public void LogKeepsThirtyDaysAndLosesNothingWithTwoWriters()
    {
        string Name(int daysAgo)
        {
            return $"justschwab-{DateTime.Today.AddDays(-daysAgo):yyyyMMdd}.log";
        }

        foreach (var name in new[] { Name(30), Name(29), "notes.log" })
        {
            File.WriteAllText(At(name), "");
        }

        using (var first = Log.Create(_folder))
        using (var second = Log.Create(_folder))
        {
            first.Information("first-line");
            second.Information("second-line");
        }

        Assert.False(File.Exists(At(Name(30))));
        Assert.True(File.Exists(At(Name(29))));
        Assert.True(File.Exists(At("notes.log")));
        var text = string.Concat(Directory.GetFiles(_folder).Select(File.ReadAllText));
        Assert.Contains("first-line", text);
        Assert.Contains("second-line", text);
    }

    [AvaloniaFact]
    public void ClearAndAuditDialogsOpen()
    {
        var store = new Store(":memory:");
        store.Save([], [Buy]);
        var window = new MainWindow(store, false);
        window.Show();

        _ = window.ClearTrades();
        var confirm = Assert.Single(window.OwnedWindows);
        Assert.Equal("确认清空", confirm.Title);
        confirm.Close(false);
        Assert.Single(store.Load());

        _ = window.ShowAudit();
        var audit = Assert.Single(window.OwnedWindows);
        Assert.Contains(audit.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text!.Contains("新增交易"));
        audit.Close(false);

        store.Save(store.Load(), [Buy with { Source = "CSV" }]);
        var reopened = new MainWindow(store, false);
        reopened.Show();
        _ = reopened.UndoImport();
        var undo = Assert.Single(reopened.OwnedWindows);
        Assert.Equal("确认撤销导入", undo.Title);
        undo.Close(false);
        Assert.Equal(2, store.Load().Count);
        window.Close();
    }
}
