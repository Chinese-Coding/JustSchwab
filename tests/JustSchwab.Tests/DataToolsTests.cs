using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.Views;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
        using var db = TestServices.OpenStore(At("a.sqlite"));
        db.Save([Buy]);
        Sql("a.sqlite", "UPDATE trades SET cents=-900");
        var change = db.GetAuditEntries().First();
        Assert.Equal("修改交易", change.Action);
        Assert.Contains("-10.00", change.Detail);
        Assert.Contains("-9.00", change.Detail);
        Assert.Throws<SqliteException>(() => Sql("a.sqlite", "DELETE FROM audit"));
        Assert.Throws<SqliteException>(() => Sql("a.sqlite", "UPDATE audit SET detail=''"));
    }

    [Fact]
    public void ManualClosingPricesAuditOnlyActualChanges()
    {
        using var db = TestServices.OpenStore(At("closes.sqlite"));
        var day = Buy.TradeDate;
        db.SaveCloses([("ABC", day, 10)], "手记");
        db.SaveCloses([("ABC", day, 10.00m)], "手记");
        db.SaveCloses([("ABC", day, 12)], "手记");
        db.SaveCloses([("ABC", day, null)], "手记");

        var entries = db.GetAuditEntries().OrderBy(a => a.Id).ToList();
        Assert.Equal(["新增历史价格", "修改历史价格", "删除历史价格"], entries.Select(a => a.Action));
        Assert.Contains("10.0 → 12.0", entries[1].Detail);
        Assert.Empty(db.GetClosingPrices());
    }

    [Fact]
    public void ClosingPriceChangesApplyInOrderWithinOneBatch()
    {
        using var db = TestServices.OpenStore(At("batch.sqlite"));
        var day = Buy.TradeDate;
        db.SaveCloses([("ABC", day, 10), ("ABC", day, 12), ("ABC", day, null), ("ABC", day, 15)], "手记");
        Assert.Equal(15m, db.GetClosingPrices()[("ABC", day)]);
        Assert.Equal(["新增历史价格", "修改历史价格", "删除历史价格", "新增历史价格"],
            db.GetAuditEntries().OrderBy(a => a.Id).Select(a => a.Action));
    }

    [Fact]
    public void DownloadedClosingPricesAreNotAudited()
    {
        using var db = TestServices.OpenStore(At("download.sqlite"));
        var day = Buy.TradeDate;
        db.SaveCloses([("ABC", day, 10)], "Massive");
        db.SaveCloses([("ABC", day, 12)], "Massive");
        db.SaveCloses([("ABC", day, null)], "手记");
        Assert.Empty(db.GetAuditEntries());
    }

    [Fact]
    public void UnchangedQuoteIsNotAuditedAgain()
    {
        using var db = TestServices.OpenStore(At("ledger.sqlite"));
        const string RefreshedTime = "2026-01-02 12:00:00.000Z";
        db.Save([], prices: new() { ["ABC"] = 1 });
        db.Save([], prices: new() { ["ABC"] = 1 }, timestamps: new() { ["ABC"] = RefreshedTime });
        Assert.Equal(RefreshedTime, db.GetQuoteTimes()["ABC"]);
        Assert.Equal("新增报价", Assert.Single(db.GetAuditEntries()).Action);
        db.Save([], prices: new() { ["ABC"] = 2 });
        var entries = db.GetAuditEntries().OrderBy(a => a.Id).ToList();
        Assert.Equal(["新增报价", "修改报价"], entries.Select(a => a.Action));
        Assert.Equal("ABC 1.0 → 2.0", entries[1].Detail);
        Sql("ledger.sqlite", "DELETE FROM quotes WHERE symbol = 'ABC'");
        Assert.Equal("删除报价", Assert.Single(db.GetAuditEntries(1)).Action);
    }

    [Fact]
    public void ClearBacksUpFirstKeepsSettingsAndCanBeRestored()
    {
        using var db = TestServices.OpenStore(At("a.sqlite"));
        db.Save([Buy], prices: new Dictionary<string, decimal> { ["ABC"] = 12 });
        db.SetCategory("ABC", "基金");
        var before = db.Load();

        var backup = db.Clear(before);

        Assert.Empty(db.Load());
        Assert.Equal(12m, db.GetLatestPrices()["ABC"]);
        Assert.Equal(1, Store.Inspect(backup));
        db.Restore(backup);
        Assert.Equal(before, db.Load());
        var actions = db.GetAuditEntries().Select(e => e.Action).ToList();
        Assert.Contains("清空交易", actions);
        Assert.Contains("从备份恢复", actions);
        Assert.Contains("删除交易", actions);
    }

    [Fact]
    public void ExportMovesLedgerAndHistoryToAnotherComputerWithoutDuplicates()
    {
        using var source = TestServices.OpenStore(At("a.sqlite"));
        source.Save([Buy]);
        source.SetCategory("ABC", "基金");
        source.Export(At("export.sqlite"));
        using var target = TestServices.OpenStore(At("b.sqlite"));

        target.Restore(At("export.sqlite"));
        target.Restore(At("export.sqlite"));

        Assert.Equal(source.Load(), target.Load());
        Assert.Single(target.GetAuditEntries(), e => e.Action == "新增分类" &&
                                           e.InsertTime == source.GetAuditEntries().Single(s => s.Action == "新增分类").InsertTime);
        var book = new Book(target.Load());
        target.ApplyCategories(book);
        Assert.Equal("基金", book.Assets["ABC"].Kind);
    }

    [Fact]
    public void UndoImportRemovesOnlyTheLatestBatch()
    {
        using var db = TestServices.OpenStore(At("a.sqlite"));
        var imported = Buy with { Source = "CSV" };
        db.Save([imported]);
        Sql("a.sqlite", "UPDATE trades SET insert_time=strftime('%Y-%m-%d %H:%M:%fZ',insert_time,'-60 seconds')");
        db.Save([imported with { Symbol = "XYZ" }, imported with { Symbol = "DEF" }]);
        db.Save([Buy]);

        var backup = db.UndoImport(db.Load());

        Assert.Equal(["ABC", "ABC"], db.Load().Select(t => t.Symbol));
        Assert.Equal(4, Store.Inspect(backup));
        Assert.Contains(db.GetAuditEntries(), e => e.Action == "撤销导入");
        db.UndoImport(db.Load());
        Assert.Equal("手记", Assert.Single(db.Load()).Source);
        Assert.Throws<Exception>(() => db.UndoImport(db.Load()));
    }

    [Fact]
    public void UndoImportIsRejectedWhenLaterTradesDependOnIt()
    {
        using var db = TestServices.OpenStore(At("a.sqlite"));
        db.Save([Buy with { Source = "CSV" }]);
        db.Save([Buy with { Action = "Sell", NetAmountInCents = 1000 }]);
        var before = db.Load();

        var error = Assert.Throws<Exception>(() => db.UndoImport(before));

        Assert.StartsWith("无法撤销", error.Message);
        Assert.Equal(before, db.Load());
        Assert.False(Directory.Exists(At("backups")));
    }

    [Fact]
    public void RestoreRejectsOtherFilesAndKeepsLedger()
    {
        using var db = TestServices.OpenStore(At("a.sqlite"));
        db.Save([Buy]);
        var before = db.Load();
        File.WriteAllText(At("text.sqlite"), "not a database");
        Sql("other.sqlite", "CREATE TABLE t(x)");

        Assert.ThrowsAny<Exception>(() => db.Restore(At("text.sqlite")));
        Assert.ThrowsAny<Exception>(() => db.Restore(At("other.sqlite")));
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

        using (var first = Program.CreateLogger(_folder))
        using (var second = Program.CreateLogger(_folder))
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
    public void ServicesCreateWindowAndLogOnlySafeFailureDetails()
    {
        var path = At("ledger.sqlite");
        using (var services = Program.BuildServices(path, _folder))
        {
            Assert.False(File.Exists(path));
            var window = services.GetRequiredService<MainWindow>();
            services.GetRequiredService<Store>().Save([Buy]);
            var logger = services.GetRequiredService<ILogger<MainWindow>>();
            logger.LogFailure("查询失败", new HttpRequestException("private-input", null, System.Net.HttpStatusCode.Forbidden));
            window.Close();
        }

        var file = Assert.Single(Directory.GetFiles(_folder, "*.log"));
        var text = File.ReadAllText(file);
        Assert.Contains("账本已保存", text);
        Assert.Contains("查询失败 (HTTP 403)", text);
        Assert.DoesNotContain("private-input", text);
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>默认不启用云端备份，打开后取消不会创建密钥或启动上传。</summary>
    [AvaloniaFact]
    public void BackupDialogDefaultsToDisabled()
    {
        using var services = Program.BuildServices(At("ledger.sqlite"), _folder);
        var window = services.GetRequiredService<MainWindow>();
        window.Show();
        _ = window.ShowBackupSettingsAsync();
        var dialog = Assert.Single(window.OwnedWindows);
        Assert.Equal("自动备份", dialog.Title);
        var controls = dialog.GetLogicalDescendants().ToList();
        var upload = Assert.Single(controls.OfType<Button>(), b => b.Content as string == "立即备份");
        Assert.False(upload.IsEnabled);
        dialog.Close(false);
        window.Close();
        Assert.False(File.Exists(At(BackupArchive.KeyName)));
    }

    [AvaloniaFact]
    public async Task BackupDialogSavesCustomIntervalAsync()
    {
        using var services = Program.BuildServices(At("ledger.sqlite"), _folder);
        var window = services.GetRequiredService<MainWindow>();
        window.Show();
        var editing = window.ShowBackupSettingsAsync();
        var dialog = Assert.Single(window.OwnedWindows);
        var controls = dialog.GetLogicalDescendants().ToList();
        var interval = Assert.Single(controls.OfType<ComboBox>());
        interval.SelectedIndex = interval.ItemCount - 1;
        var custom = Assert.Single(controls.OfType<TextBox>(), t => t.Text == "5");
        var save = Assert.Single(controls.OfType<Button>(), b => b.Content as string == "保存");
        custom.Text = "0";
        save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(dialog.IsVisible);
        custom.Text = "47";
        save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await editing;
        Assert.Equal(47, services.GetRequiredService<AutomaticBackup>().Options.IntervalMinutes);
        Assert.Equal(47, new SettingsService(_folder).Current.Backup.IntervalMinutes);
        Assert.False(File.Exists(At(BackupArchive.KeyName)));
        window.Close();
    }

    [AvaloniaFact]
    public void FolderActionsAreAvailableWithAndWithoutALoadedLedger()
    {
        var path = At("ledger.sqlite");
        using var store = TestServices.OpenStore(path);
        var main = TestServices.CreateWindow(store);
        main.Show();
        var button = main.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "DataMenu");
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        var items = menu.Items.OfType<MenuItem>().Select(i => i.Header).ToList();
        Assert.Contains(AppFolders.LedgerLabel, items);
        Assert.Contains(AppFolders.LogsLabel, items);
        main.Close();

        var warning = AppFolders.CreateIncompatibleLedgerWindow(path, NullLogger.Instance);
        warning.Show();
        var controls = warning.GetLogicalDescendants().ToList();
        Assert.Contains(controls.OfType<SelectableTextBlock>(), text => text.Text == path);
        var actions = controls.OfType<Button>().Select(b => b.Content).ToList();
        Assert.Contains(AppFolders.LedgerLabel, actions);
        Assert.Contains(AppFolders.LogsLabel, actions);
        warning.Close();
    }

    [AvaloniaFact]
    public void ClearAndAuditDialogsOpen()
    {
        using var store = TestServices.OpenStore(At("ledger.sqlite"));
        store.Save([Buy]);
        var window = TestServices.CreateWindow(store);
        window.Show();

        _ = window.ClearTradesAsync();
        var confirm = Assert.Single(window.OwnedWindows);
        Assert.Equal("确认清空", confirm.Title);
        confirm.Close(false);
        Assert.Single(store.Load());

        _ = window.ShowAuditAsync();
        var audit = Assert.Single(window.OwnedWindows);
        Assert.Contains(audit.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text!.Contains("新增交易"));
        audit.Close(false);

        store.Save([Buy with { Source = "CSV" }]);
        var reopened = TestServices.CreateWindow(store);
        reopened.Show();
        _ = reopened.UndoImportAsync();
        var undo = Assert.Single(reopened.OwnedWindows);
        Assert.Equal("确认撤销导入", undo.Title);
        undo.Close(false);
        reopened.Close();
        Assert.Equal(2, store.Load().Count);
        window.Close();
    }

    [Fact]
    public void SchemaSetsVersionAndNewerVersionsAreNeverOverwritten()
    {
        var path = At("version.sqlite");
        using (var store = TestServices.OpenStore(path))
        {
            store.Save([Buy]);
        }

        using var raw = new SqliteConnection($"Data Source={path};Pooling=False");
        raw.Open();
        using var command = raw.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal((long)Store.SchemaVersion, command.ExecuteScalar());
        var future = Store.SchemaVersion + 1;
        Sql("version.sqlite", $"PRAGMA user_version = {future}");
        Assert.Throws<InvalidDataException>(() => TestServices.OpenStore(path));
        Assert.Throws<InvalidDataException>(() => Store.Inspect(path));
        Assert.Equal((long)future, command.ExecuteScalar());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OlderLedgerIsRejectedWithoutChanges(int version)
    {
        Sql("old.sqlite", $"PRAGMA user_version = {version}");
        var path = At("old.sqlite");
        var bytes = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => TestServices.OpenStore(path));
        Assert.Throws<InvalidDataException>(() => Store.Inspect(path));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void IncompatibleLedgerCannotBeOpenedOrRestoredAndIsNotChanged()
    {
        using var current = TestServices.OpenStore(At("current.sqlite"));
        current.Save([Buy]);
        var original = current.Load();
        Sql("legacy.sqlite", "CREATE TABLE trades(id INTEGER PRIMARY KEY, added_utc TEXT)");
        var path = At("legacy.sqlite");
        var bytes = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => TestServices.OpenStore(path));
        Assert.Throws<InvalidDataException>(() => current.Restore(path));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(original, current.Load());
        Assert.False(Directory.Exists(At("backups")));
    }

    [Fact]
    public void WritesPreserveInsertionTimeAndSeparateMarketTime()
    {
        using var db = TestServices.OpenStore(At("times.sqlite"));
        db.Save([Buy], prices: new() { ["ABC"] = 10 });
        db.SetCategory("ABC", "基金");
        db.SaveCloses([("ABC", Buy.TradeDate, 10)], "手记");
        const string OriginalTimestamp = "2020-01-01 00:00:00.000Z";
        const string QuoteTimestamp = "2019-12-31 23:59:00.000Z";
        string[] tables = ["trades", "quotes", "categories", "closes"];
        using var raw = new SqliteConnection($"Data Source={At("times.sqlite")};Pooling=False");
        raw.Open();
        using var command = raw.CreateCommand();
        foreach (var table in tables)
        {
            command.CommandText = $"SELECT insert_time = update_time FROM {table}";
            Assert.Equal(1L, command.ExecuteScalar());
            Sql("times.sqlite", $"UPDATE {table} SET insert_time='{OriginalTimestamp}', update_time='{OriginalTimestamp}'");
        }

        var current = db.Load();
        db.Save([], prices: new() { ["ABC"] = 20 }, timestamps: new() { ["ABC"] = QuoteTimestamp },
            fees: [current.Single() with { FeeInCents = 50 }]);
        db.SetCategory("ABC", "股票");
        db.SaveCloses([("ABC", Buy.TradeDate, 20)], "手记");
        Assert.Equal(QuoteTimestamp, db.GetQuoteTimes()["ABC"]);
        foreach (var table in tables)
        {
            command.CommandText = $"SELECT insert_time = '{OriginalTimestamp}' AND update_time > '{OriginalTimestamp}' FROM {table}";
            Assert.Equal(1L, command.ExecuteScalar());
        }
    }
}
