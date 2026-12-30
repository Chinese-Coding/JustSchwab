using Avalonia;
using Avalonia.Controls;
using JustSchwab.Data;
using JustSchwab.Services;

namespace JustSchwab.Views;

internal partial class MainWindow
{
    // 这个文件存在表示用户关闭了“启动时更新”。
    private static readonly string Offline = Path.Combine(Program.Root, "quotes.offline");
    private readonly TextBlock _quoteStatus = Label("", 12);
    private readonly Button _refresh;
    private Dictionary<string, string> _quoteTimes = new();
    private bool _closed;

    // 搭建底部状态栏（外观、自动更新开关、刷新按钮）。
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
                    File.WriteAllText(Offline, "");
                }
            }
            catch (Exception ex)
            {
                await Message("无法保存行情偏好", ex.Message);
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
        var controls = Line(ThemePicker(), auto, _refresh);
        controls.Margin = new Thickness(12, 0, 0, 0);
        Dock(footer, controls, Avalonia.Controls.Dock.Right);
        footer.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children = { _status, _quoteStatus }
        });
        Dock(root, footer, Avalonia.Controls.Dock.Bottom);
        Closed += (_, _) => _closed = true;
        Opened += async (_, _) =>
        {
            if (_rows.Count > 0 && auto.IsChecked == true)
            {
                await UpdateQuotes();
            }
        };
    }

    // 并发查询所有持仓的报价（最多同时 3 个），成功的写入账本，失败的保留原值。
    private async Task UpdateQuotes()
    {
        if (!_refresh.IsEnabled)
        {
            return;
        }

        _refresh.IsEnabled = false;
        _quoteStatus.Text = "正在查询 Yahoo Finance…";
        var snapshot = _rows;
        var holdings = _book.assets.Values.Where(p => p.qty != 0).ToList();
        Log.Info($"开始更新报价：{holdings.Count} 项持仓");
        try
        {
            using var limit = new SemaphoreSlim(3);
            var results = await Task.WhenAll(holdings.Select(async p =>
            {
                await limit.WaitAsync();
                try
                {
                    var ticker = Market.Ticker(p.kind, p.code);
                    if (ticker == null)
                    {
                        return (Code: p.code, Price: 0m, Time: "", Error: "需手填或导入");
                    }

                    var quote = await Market.Fetch(ticker);
                    return (Code: p.code, quote.Price, Time: Store.UtcText(quote.Time),
                        Error: "");
                }
                catch (Exception e)
                {
                    Log.Error("报价查询失败：" + p.code, e);
                    return (Code: p.code, Price: 0m, Time: "", Error: e.Message);
                }
                finally
                {
                    limit.Release();
                }
            }));
            if (_closed)
            {
                return;
            }

            // 查询期间账本被重新加载过，这次结果作废。
            if (snapshot != _rows)
            {
                Log.Warn("报价结果作废：查询期间账本有变动");
                _quoteStatus.Text = "账本有变动，请重新刷新报价";
                return;
            }

            var good = results.Where(r => r.Price > 0).ToList();
            if (good.Count > 0)
            {
                _db.Save(_rows, [], prices: good.ToDictionary(r => r.Code, r => r.Price),
                    timestamps: good.ToDictionary(r => r.Code, r => r.Time));
                Reload();
            }

            var bad = results.Where(r => r.Price == 0).ToList();
            Log.Info($"报价更新结束：成功 {good.Count}，未更新 {bad.Count}");
            if (bad.Count > 0)
            {
                Log.Warn("未更新的代码：" + string.Join("、", bad.Select(r => r.Code)));
            }

            _quoteStatus.Text = $"Yahoo Finance · {DateTime.Now:HH:mm} 更新 {good.Count}/{holdings.Count} 项，报价可能延迟"
                                + (bad.Count == 0
                                    ? ""
                                    : "   ·   未更新（保留原值） " + string.Join("、", bad.Select(r => r.Code)));
            ToolTip.SetTip(_quoteStatus, string.Join("\n", bad.Select(r => r.Code + "  " + r.Error)));
        }
        catch (Exception ex)
        {
            Log.Error("报价更新失败", ex);
            _quoteStatus.Text = "更新失败，保留原报价 · " + ex.Message;
        }
        finally
        {
            _refresh.IsEnabled = true;
        }
    }
}
