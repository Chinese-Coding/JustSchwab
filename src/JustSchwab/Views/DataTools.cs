using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using JustSchwab.Data;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>主窗口的账本维护操作。</summary>
internal partial class MainWindow
{
    private static readonly FilePickerFileType BackupType = new("JustSchwab 备份") { Patterns = ["*.sqlite"] };

    /// <summary>
    /// 右上角“数据”菜单：备份、恢复、操作记录、撤销导入、清空。实际的数据操作在 Store 里。
    /// </summary>
    private Button CreateDataMenu()
    {
        var button = CreateTaskButton("数据 ▾", () => Task.CompletedTask);
        button.Name = "DataMenu";
        var menu = new MenuFlyout();
        Item("导出备份…", ExportBackupAsync);
        Item("从备份恢复…", RestoreBackupAsync);
        Item("操作记录", ShowAuditAsync);
        menu.Items.Add(new Separator());
        Item("撤销上次导入…", UndoImportAsync);
        Item("清空交易…", ClearTradesAsync);
        menu.Items.Add(new Separator());
        Item(AppFolders.LedgerLabel, () => AppFolders.OpenAsync(this, Program.Root, _logger));
        Item(AppFolders.LogsLabel, () => AppFolders.OpenAsync(this, AppFolders.Logs, _logger));
        button.Flyout = menu;
        return button;

        void Item(string title, Func<Task> action)
        {
            var item = new MenuItem { Header = title };
            item.Click += async (_, _) =>
            {
                try
                {
                    await action();
                }
                catch (Exception e)
                {
                    _logger.LogFailure($"操作未完成：{title}", e);
                    await ShowMessageAsync("操作未完成", e.Message);
                }
            };
            menu.Items.Add(item);
        }
    }

    /// <summary>选择导出位置并保存账本备份。</summary>
    private async Task ExportBackupAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出备份",
            SuggestedFileName = $"JustSchwab-{DateTime.Now:yyyyMMdd-HHmm}.sqlite",
            DefaultExtension = "sqlite",
            FileTypeChoices = [BackupType],
            ShowOverwritePrompt = true
        });
        if (file == null)
        {
            return;
        }

        var path = file.TryGetLocalPath() ?? throw new Exception("请选择本地位置");
        _db.Export(path);
        await ShowMessageAsync("导出完成", path + "\n\n文件包含全部账目，请妥善保管。");
    }

    /// <summary>检查备份并在用户确认后恢复账本。</summary>
    private async Task RestoreBackupAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = "从备份恢复", FileTypeFilter = [BackupType] });
        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath() ?? throw new Exception("请选择本地文件");
        var count = Store.Inspect(path);
        await ShowDialogAsync("确认恢复",
            CreateWrappedText($"当前 {_rows.Count} 笔交易将替换为备份中的 {count} 笔，报价和分类一并替换。\n" +
                    "恢复前会自动备份当前账本。"),
            "恢复", () =>
            {
                _db.Restore(path);
                Reload();
            });
    }

    /// <summary>
    /// 确认后撤销最近一次导入，并告知备份位置。
    /// </summary>
    internal async Task UndoImportAsync()
    {
        var batch = Store.GetLastImportBatch(_rows);
        if (batch.Count == 0)
        {
            await ShowMessageAsync("撤销上次导入", "没有可撤销的导入");
            return;
        }

        string? backup = null;
        await ShowDialogAsync("确认撤销导入",
            CreateWrappedText($"将删除 {batch[0].InsertTime.ToLocalTime():yyyy-MM-dd HH:mm:ss} 导入的 {batch.Count} 笔交易，" +
                    $"交易日 {batch.Min(t => t.TradeDate):yyyy-MM-dd} 至 {batch.Max(t => t.TradeDate):yyyy-MM-dd}。\n" +
                    "手动添加的交易保留。撤销前会自动备份。"),
            "撤销导入", () =>
            {
                backup = _db.UndoImport(_rows);
                Reload();
            });
        if (backup != null)
        {
            await ShowMessageAsync("已撤销", "撤销前的账本备份在：\n" + backup);
        }
    }

    /// <summary>
    /// 确认后清空全部交易。
    /// </summary>
    internal async Task ClearTradesAsync()
    {
        if (_rows.Count == 0)
        {
            await ShowMessageAsync("清空交易", "当前没有交易");
            return;
        }

        var manual = _rows.Count(t => t.Source == "手记");
        string? backup = null;
        await ShowDialogAsync("确认清空",
            CreateWrappedText($"将删除全部 {_rows.Count} 笔交易，其中手动添加 {manual} 笔（无法从嘉信重新导入）。\n" +
                    "分类和报价保留。清空前会自动备份，可用“从备份恢复”找回。"),
            "清空", () =>
            {
                backup = _db.Clear(_rows);
                Reload();
            });
        if (backup != null)
        {
            await ShowMessageAsync("已清空", "清空前的账本备份在：\n" + backup);
        }
    }

    /// <summary>
    /// 显示操作记录。
    /// </summary>
    internal Task ShowAuditAsync()
    {
        var list = new StackPanel { Spacing = 8 };
        foreach (var entry in _db.GetAuditEntries())
        {
            list.Children.Add(
                CreateWrappedText($"{entry.InsertTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {entry.Action}\n{entry.Detail}"));
        }

        if (list.Children.Count == 0)
        {
            list.Children.Add(CreateLabel("暂无记录"));
        }

        return ShowDialogAsync("操作记录（最近 500 条）", new ScrollViewer { Content = list, MaxHeight = 560 }, "关闭",
            cancel: false);
    }

    /// <summary>创建可自动换行的说明文字。</summary>
    private static TextBlock CreateWrappedText(string text)
    {
        var block = CreateLabel(text, 13);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
