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

        var options = _backup.Options;
        var enabled = new CheckBox { Content = "启用自动备份", IsChecked = options.Enabled };
        var host = new TextBox { Text = options.Host, Watermark = "SSH 主机别名，例如 schwab-backup" };
        int[] minutes = [5, 15, 30, 60, 360, 720, 1440];
        var index = Array.IndexOf(minutes, options.IntervalMinutes);
        var interval = new ComboBox
        {
            ItemsSource = new[] { "5 分钟", "15 分钟", "30 分钟", "1 小时", "6 小时", "12 小时", "24 小时", "自定义" },
            SelectedIndex = index < 0 ? minutes.Length : index,
            Width = 130
        };
        var custom = new TextBox { Text = options.IntervalMinutes.ToString(), Width = 90 };
        var customRow = CreateRowPanel(custom, CreateLabel("分钟"));
        customRow.IsVisible = index < 0;
        interval.SelectionChanged += (_, _) => customRow.IsVisible = interval.SelectedIndex == minutes.Length;
        var startup = new CheckBox { Content = "启动时检查", IsChecked = options.OnStartup };
        var exit = new CheckBox { Content = "退出时检查", IsChecked = options.OnExit };
        var change = new CheckBox { Content = "账本变化时检查", IsChecked = options.OnChange };
        var status = CreateWrappedText(_backup.Status);
        var times = CreateWrappedText(ScheduleText());
        var upload = CreateTaskButton("立即备份", () => _backup.CheckAsync(force: true));
        var result = CreateWrappedText("");
        using var closing = new CancellationTokenSource();
        var test = CreateTaskButton("测试连接", TestAsync);
        host.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty)
            {
                UpdateActions();
            }
        };
        host.TextChanged += (_, _) =>
        {
            result.Text = "";
            UpdateActions();
        };
        enabled.IsCheckedChanged += (_, _) => UpdateActions();
        UpdateActions();
        var body = new StackPanel
        {
            Spacing = 9,
            Children =
            {
                enabled, host,
                CreateWrappedText("用 SSH 配置指定用户和私钥，先核对服务器指纹。测试会在远端 justschwab 目录创建、改名并删除空文件。"),
                CreateRowPanel(CreateLabel("检查间隔"), interval, customRow),
                CreateRowPanel(startup, exit, change),
                CreateWrappedText("首次启用或更换主机后约 5 秒检查。自动检查跳过未变化的账本，立即备份会强制上传。"),
                CreateWrappedText($"请将账本目录里的 {BackupArchive.KeyName} 另存到安全位置，丢失将无法恢复。远端历史版本需自行清理。"),
                times, status, CreateRowPanel(test, upload), result
            }
        };
        _backup.StatusChanged += UpdateStatus;
        try
        {
            await ShowDialogAsync("自动备份", body, "保存", () =>
            {
                var selected = interval.SelectedIndex;
                int intervalMinutes;
                if (selected >= 0 && selected < minutes.Length)
                {
                    intervalMinutes = minutes[selected];
                }
                else if (!int.TryParse(custom.Text, out intervalMinutes))
                {
                    throw new ArgumentException("请填写整数分钟数。");
                }

                _backup.Configure(options with
                {
                    Enabled = enabled.IsChecked == true,
                    Host = host.Text?.Trim() ?? "",
                    IntervalMinutes = intervalMinutes,
                    OnStartup = startup.IsChecked == true,
                    OnExit = exit.IsChecked == true,
                    OnChange = change.IsChecked == true
                });
            });
        }
        finally
        {
            await closing.CancelAsync();
            _backup.StatusChanged -= UpdateStatus;
        }

        return;

        string ScheduleText() =>
            $"上次成功上传    {_backup.LastSuccess?.ToString("yyyy-MM-dd HH:mm:ss") ?? "暂无"}\n" +
            $"下次自动检查    {_backup.NextCheck?.ToString("yyyy-MM-dd HH:mm:ss") ?? "未安排"}";

        void UpdateStatus(string message, bool failed) => Dispatcher.UIThread.Post(() =>
        {
            status.Text = message;
            times.Text = ScheduleText();
        });

        void UpdateActions()
        {
            test.IsEnabled = host.IsEnabled && !string.IsNullOrWhiteSpace(host.Text);
            upload.IsEnabled = options.Enabled && enabled.IsChecked == true && host.Text?.Trim() == options.Host;
        }

        async Task TestAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            host.IsEnabled = false;
            result.Text = "正在测试连接…";
            try
            {
                await SftpUpload.TestAsync(host.Text?.Trim() ?? "", timeout.Token);
                result.Text = "连接成功，远端目录可写、可改名和删除。";
            }
            catch (Exception e)
            {
                result.Text = e switch
                {
                    OperationCanceledException => "连接测试超时或已取消。",
                    System.ComponentModel.Win32Exception => "无法启动 sftp，请安装 OpenSSH 客户端。",
                    _ => e.Message
                };
            }
            finally
            {
                host.IsEnabled = true;
            }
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
