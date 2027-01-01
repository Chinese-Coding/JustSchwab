using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.Utilities;

namespace JustSchwab.Views;

/// <summary>交易录入与导入对话框。</summary>
internal partial class MainWindow
{
    /// <summary>
    /// 通用弹窗。点确定时执行 apply；apply 抛异常则在弹窗内显示错误且不关闭。
    /// </summary>
    private Task<bool> ShowDialogAsync(string title, Control body, string ok, Action? apply = null, bool cancel = true,
        double width = 550)
    {
        var win = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 730,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Decorate(win);
        var box = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var err = CreateLabel("");
        err.Foreground = Loss;
        err.TextWrapping = TextWrapping.Wrap;
        box.Children.Add(body);
        box.Children.Add(err);
        var actions = CreateRowPanel();
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        if (cancel)
        {
            actions.Children.Add(CreateButton("取消", () => win.Close(false)));
        }

        actions.Children.Add(CreateButton(ok, () =>
        {
            try
            {
                apply?.Invoke();
                win.Close(true);
            }
            catch (Exception e)
            {
                _logger.LogFailure($"操作未完成：{title}", e);
                err.Text = e.Message;
            }
        }, true));
        box.Children.Add(actions);
        win.Content = new ScrollViewer { Content = box };
        return win.ShowDialog<bool>(this);
    }

    /// <summary>
    /// 只有“关闭”按钮的提示框。
    /// </summary>
    private Task<bool> ShowMessageAsync(string title, string text)
    {
        return ShowDialogAsync(title,
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "关闭", cancel: false);
    }

    /// <summary>
    /// 删除单笔交易。
    /// </summary>
    private Task DeleteTradeAsync(Trade t)
    {
        return ShowDialogAsync("确认删除", CreateLabel($"{t.TradeDate:yyyy-MM-dd}  {GetActionName(t.Action)}  {t.Symbol}   {FormatAmount(t.NetAmountInDollars)}"),
            "删除", () =>
            {
                _db.Save([], t.Id);
                Reload();
            });
    }

    /// <summary>
    /// 手动录入某个证券的报价。
    /// </summary>
    private Task EditQuoteAsync(string s)
    {
        var price = new TextBox { Text = _prices.TryGetValue(s, out var v) ? FormatQuantity(v) : "", Watermark = "美元" };
        return ShowDialogAsync(s + "  ·  报价", price, "保存", () =>
        {
            if (string.IsNullOrWhiteSpace(price.Text))
            {
                throw new Exception("缺少报价");
            }

            _db.Save([], prices: new Dictionary<string, decimal> { { s, NumberParser.Parse(price.Text) } });
            Reload();
        });
    }

    /// <summary>
    /// “记一笔”表单。options 是存入账本的嘉信操作名，labels 是对应的中文，两个数组顺序必须一致。
    /// </summary>
    private Task EnterTradeAsync()
    {
        var form = new StackPanel { Spacing = 10 };
        var date = Input("交易日");
        date.Text = Market.GetCurrentMarketDate().ToString("yyyy-MM-dd");
        string[] options =
        [
            "Buy", "Sell", "Wire Received", "Wire Sent", "Cash Dividend", "Qualified Dividend", "NRA Tax Adj",
            "Reinvest Dividend", "Reinvest Shares", "Sell to Open", "Buy to Close", "Buy to Open", "Sell to Close",
            "Expired", "Matured", "Bank Interest", "Service Fee"
        ];
        string[] labels =
        [
            "买入", "卖出", "入金", "出金", "现金股息", "合格股息", "预扣税", "再投资股息", "再投资买入", "卖出开仓", "买入平仓", "买入开仓", "卖出平仓", "期权到期",
            "国债兑付", "利息", "服务费"
        ];
        var action = new ComboBox
        {
            ItemsSource = labels.Zip(options, (label, option) => label + "   " + option),
            SelectedIndex = 0
        };
        Field("交易类型", action);
        var code = Input("证券或完整合约", "SCHD 或 SCHD 12/18/2026 33.00 P");
        var quantity = Input("数量 / 面值");
        var price = Input("成交价", "国债按每百美元报价");
        var fee = Input("手续费", "可留空");
        var cash = Input("含费净额（正数）", "买卖留空自动计算");
        var note = Input("备注");
        return ShowDialogAsync("记一笔", form, "保存交易", () =>
        {
            var t = ManualTradeFactory.Create(new ManualTradeInput(
                date.Text ?? "", options[action.SelectedIndex], code.Text ?? "", quantity.Text ?? "", price.Text ?? "",
                fee.Text ?? "", cash.Text ?? "", note.Text ?? ""));
            _db.Save([t]);
            Reload();
            NavigateTo(2);
        });

        void Field(string title, Control c)
        {
            var name = CreateLabel(title);
            name.Width = 134;
            c.Width = 340;
            form.Children.Add(CreateRowPanel(name, c));
        }

        TextBox Input(string title, string hint = "")
        {
            var box = new TextBox { Watermark = hint };
            Field(title, box);
            return box;
        }
    }

    /// <summary>
    /// 导入文件。quote=true 导入报价 CSV，否则导入交易。
    /// </summary>
    private async Task ImportAsync(bool quote)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = quote ? "持仓报价 CSV" : "嘉信交易 CSV / JSON" });
        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath() ?? throw new Exception("请选择本地文件");
        if (quote)
        {
            var prices = QuoteImporter.ReadFromFile(path, _book);
            if (prices.Count == 0)
            {
                throw new Exception("没有匹配的报价");
            }

            await ShowDialogAsync("持仓报价", CreateLabel($"更新 {prices.Count} 项，其余保留原报价"), "更新", () =>
            {
                _db.Save([], prices: prices);
                Reload();
            });
            return;
        }

        // 过滤掉账本里已有的交易，让用户勾选确认。
        var incoming = TradeImporter.ReadFromFile(path);
        var added = TradeMatcher.FindNewTrades(_rows, incoming);
        var fees = TradeMatcher.FindFeeUpdates(_rows, incoming);
        if (added.Count == 0 && fees.Count == 0)
        {
            await ShowMessageAsync("导入交易", $"读取 {incoming.Count} 笔，无新增交易");
            return;
        }

        var panel = new StackPanel { Spacing = 9 };
        panel.Children.Add(CreateLabel($"待添加 {added.Count} 笔    已匹配 {incoming.Count - added.Count} 笔"));
        if (fees.Count > 0)
        {
            panel.Children.Add(CreateLabel($"将为 {fees.Count} 笔已有记录补填手续费"));
        }

        var list = new StackPanel();
        var checks = new List<CheckBox>();
        foreach (var t in added)
        {
            // 和某条手动记录的日期、代码、数量相同时默认不勾选，避免重复入账。
            var match = TradeMatcher.MatchesManual(_rows, t);
            var check = new CheckBox
            {
                IsChecked = !match,
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"{t.TradeDate:yyyy-MM-dd}  {GetActionName(t.Action)}  {t.Symbol}  {FormatQuantity(t.Quantity)}   {FormatAmount(t.NetAmountInDollars)}" +
                           (match ? "  · 核对手记" : "")
                }
            };
            list.Children.Add(check);
            checks.Add(check);
        }

        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 400 });
        await ShowDialogAsync("确认导入", panel, "导入所选", () =>
        {
            List<Trade> selected = [.. added.Where((_, i) => checks[i].IsChecked == true)];
            if (selected.Count == 0 && fees.Count == 0)
            {
                throw new Exception("未选中交易");
            }

            _db.Save(selected, fees: fees);
            Reload();
            NavigateTo(2);
        });
    }
}
