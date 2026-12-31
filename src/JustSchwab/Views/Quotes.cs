using Avalonia;
using Avalonia.Controls;
using JustSchwab.Services;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Views;

/// <summary>持仓报价的刷新与状态显示。</summary>
internal partial class MainWindow
{
    // 这个文件存在表示用户关闭了“启动时更新”。
    private static readonly string Offline = Path.Combine(Program.Root, "quotes.offline");
    private readonly TextBlock _quoteStatus = CreateLabel("", 12);
    private readonly Button _refresh;
    private Dictionary<string, string> _quoteTimes = new();
    private bool _closed;

    /// <summary>
    /// 搭建底部状态栏（外观、自动更新开关、刷新按钮）。
    /// </summary>
    private void SetupQuotes(DockPanel root, bool updateOnStartup)
    {
        var auto = new CheckBox { Content = "启动时更新", IsChecked = updateOnStartup, FontSize = 12 };
        ToolTip.SetTip(auto, "向 Yahoo Finance 查询持仓代码，常规交易时段报价可能延迟。国债请导入或手填。");
        auto.Click += async (_, _) =>
        {
            try
            {
                if (auto.IsChecked == true)
                {
                    File.Delete(Offline);
                }
                else
                {
                    await File.WriteAllTextAsync(Offline, "");
                }

                _logger.LogInformation("启动时更新报价：{Status}", auto.IsChecked == true ? "开启" : "关闭");
            }
            catch (Exception ex)
            {
                _logger.LogFailure("无法保存行情偏好", ex);
                await ShowMessageAsync("无法保存行情偏好", ex.Message);
            }
        };
        _refresh.FontSize = 12;
        _refresh.Padding = new Thickness(12, 6);
        _status.FontSize = _quoteStatus.FontSize = 12;
        _status.Foreground = _quoteStatus.Foreground = Muted;
        _status.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _quoteStatus.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _quoteStatus.Text = "Yahoo Finance · 美元报价可能延迟，国债请手填或导入";
        var footer = new DockPanel { Margin = new Thickness(2, 8, 0, 0) };
        var controls = CreateRowPanel(CreateThemePicker(), auto, _refresh);
        controls.Margin = new Thickness(12, 0, 0, 0);
        Dock(footer, controls, Avalonia.Controls.Dock.Right);
        _backupWarning.Foreground = Loss;
        _backupWarning.IsVisible = false;
        if (_backup != null)
        {
            _backup.StatusChanged += ShowBackupStatus;
            Closed += (_, _) => _backup.StatusChanged -= ShowBackupStatus;
        }

        footer.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children = { _status, _quoteStatus, _backupWarning }
        });
        Dock(root, footer, Avalonia.Controls.Dock.Bottom);
        Closed += (_, _) => _closed = true;
        Opened += async (_, _) =>
        {
            if (_rows.Count > 0 && auto.IsChecked == true)
            {
                await UpdateQuotesAsync();
            }
        };
    }

    /// <summary>
    /// 并发查询所有持仓的报价（最多同时 3 个），成功的写入账本，失败的保留原值。
    /// </summary>
    private async Task UpdateQuotesAsync()
    {
        if (!_refresh.IsEnabled)
        {
            return;
        }

        _refresh.IsEnabled = false;
        _quoteStatus.Text = "正在查询 Yahoo Finance…";
        var snapshot = _rows;
        var holdings = _book.GetOpenPositions();
        _logger.LogInformation("开始更新报价：{Count} 项持仓", holdings.Count);
        try
        {
            var (decimals, dictionary, bad) = await _quoteUpdate.FetchAllAsync(holdings);
            if (_closed)
            {
                return;
            }

            // 查询期间账本被重新加载过，这次结果作废。
            if (snapshot != _rows)
            {
                _logger.LogWarning("报价结果作废：查询期间账本有变动");
                _quoteStatus.Text = "账本有变动，请重新刷新报价";
                return;
            }

            if (decimals.Count > 0)
            {
                _db.Save([], prices: decimals, timestamps: dictionary);
                Reload();
            }

            _logger.LogInformation("报价更新结束：成功 {Succeeded}，未更新 {Failed}", decimals.Count, bad.Count);
            var failedCodes = string.Join("、", bad.Select(r => r.Code));
            if (bad.Count > 0)
            {
                _logger.LogWarning("未更新的代码：{Symbols}", failedCodes);
            }

            _quoteStatus.Text = $"Yahoo Finance · {DateTime.Now:HH:mm} 更新 {decimals.Count}/{holdings.Count} 项，报价可能延迟"
                                + (bad.Count == 0
                                    ? ""
                                    : "   ·   未更新（保留原值） " + failedCodes);
            ToolTip.SetTip(_quoteStatus, string.Join("\n", bad.Select(r => r.Code + "  " + r.Error)));
        }
        catch (Exception ex)
        {
            _logger.LogFailure("报价更新失败", ex);
            _quoteStatus.Text = "更新失败，保留原报价 · " + ex.Message;
        }
        finally
        {
            _refresh.IsEnabled = true;
        }
    }
}
