using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using JustSchwab.Data;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>主窗口的账本维护操作。</summary>
internal partial class MainWindow
{
    private readonly AutomaticBackup? _backup;
    private readonly TextBlock _backupWarning = CreateLabel("自动备份失败，请查看“数据 → 自动备份”", 12);
    private static readonly FilePickerFileType RestoreType = new("JustSchwab 备份") { Patterns = ["*.sqlite", "*.jsbak"] };
    private static readonly FilePickerFileType BackupType = new("JustSchwab 备份") { Patterns = ["*.sqlite"] };

    /// <summary>
    /// 右上角“数据”菜单：备份、恢复、操作记录、撤销导入、清空。实际的数据操作在 Store 里。
    /// </summary>
    private Button CreateDataMenu()
    {
        var button = CreateTaskButton("数据 ▾", () => Task.CompletedTask);
        button.Name = "DataMenu";
        var menu = new MenuFlyout();
        Item("自动备份…", ShowBackupSettingsAsync);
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

    /// <summary>备份中断时在主窗口提示，具体原因在自动备份窗口显示。</summary>
    private void ShowBackupStatus(string message, bool failed)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _backupWarning.IsVisible = failed;
            ToolTip.SetTip(_backupWarning, message);
        });
    }

    /// <summary>主机使用系统 SSH 配置，桌面端不收集服务器密码或私钥。</summary>
    internal async Task ShowBackupSettingsAsync()
    {
        if (_backup == null)
        {
            return;
        }

        var host = new TextBox { Text = _backup.Host, Watermark = "例如 schwab-backup，留空关闭" };
        var status = CreateWrappedText(_backup.Status);
        var upload = CreateTaskButton("立即备份", () => _backup.CheckAsync(force: true));
        upload.IsEnabled = _backup.Host.Length > 0;
        host.TextChanged += (_, _) => upload.IsEnabled = _backup.Host.Length > 0 && host.Text?.Trim() == _backup.Host;
        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                CreateWrappedText("SSH 主机别名（SFTP）"),
                host,
                CreateWrappedText("请先配置 OpenSSH 免交互登录，确认主机指纹，并在远端登录目录创建 justschwab 文件夹。" +
                    "保存后自动上传，账本更新后和每 5 分钟检查一次。"),
                CreateWrappedText($"首次启用后，请将账本目录里的 {BackupArchive.KeyName} 另存到安全位置。" +
                    "丢失密钥将无法恢复。远端历史版本需自行清理。"),
                status, upload
            }
        };
        _backup.StatusChanged += UpdateStatus;
        try
        {
            await ShowDialogAsync("自动备份", body, "保存", () => _backup.Configure(host.Text?.Trim() ?? ""));
        }
        finally
        {
            _backup.StatusChanged -= UpdateStatus;
        }

        return;

        void UpdateStatus(string message, bool failed) => Dispatcher.UIThread.Post(() => status.Text = message);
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
            { Title = "从备份恢复", FileTypeFilter = [RestoreType] });
        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath() ?? throw new Exception("请选择本地文件");
        if (!path.EndsWith(".jsbak", StringComparison.OrdinalIgnoreCase))
        {
            await ConfirmRestoreAsync(path);
            return;
        }

        var archive = _backup?.Archive ?? throw new InvalidOperationException("自动备份服务不可用");
        await archive.WithDecryptedSnapshotAsync(path, ConfirmRestoreAsync);
    }

    /// <summary>普通导出与已解密快照共用检查和恢复确认。</summary>
    private async Task ConfirmRestoreAsync(string path)
    {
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
