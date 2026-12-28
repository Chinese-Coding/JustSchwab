using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Views;

internal partial class MainWindow
{
    // 通用弹窗。点确定时执行 apply；apply 抛异常则在弹窗内显示错误且不关闭。
    private Task<bool> Dialog(string title, Control body, string ok, Action? apply = null, bool cancel = true)
    {
        var win = new Window
        {
            Title = title,
            Width = 550,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 730,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Decorate(win);
        var box = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var err = Label("");
        err.Foreground = Loss;
        err.TextWrapping = TextWrapping.Wrap;
        box.Children.Add(body);
        box.Children.Add(err);
        var actions = Line();
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        if (cancel)
        {
            actions.Children.Add(Click("取消", () => win.Close(false)));
        }

        actions.Children.Add(Click(ok, () =>
        {
            try
            {
                apply?.Invoke();
                win.Close(true);
            }
            catch (Exception e)
            {
                Log.Error("操作未完成：" + title, e);
                err.Text = e.Message;
            }
        }, true));
        box.Children.Add(actions);
        win.Content = new ScrollViewer { Content = box };
        return win.ShowDialog<bool>(this);
    }

    // 只有“关闭”按钮的提示框。
    private Task<bool> Message(string title, string text)
    {
        return Dialog(title,
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "关闭", cancel: false);
    }

    // 删除单笔交易。
    private Task Delete(Trade t)
    {
        return Dialog("确认删除", Label($"{t.Day:yyyy-MM-dd}  {ActionName(t.Action)}  {t.Symbol}   {F(t.Cash)}"),
            "删除", () =>
            {
                _db.Save(_rows, [], t.Id);
                Reload();
            });
    }

    // 手动录入某个证券的报价。
    private Task Quote(string s)
    {
        var price = new TextBox { Text = _prices.TryGetValue(s, out var v) ? D(v) : "", Watermark = "美元" };
        return Dialog(s + "  ·  报价", price, "保存", () =>
        {
            if (string.IsNullOrWhiteSpace(price.Text))
            {
                throw new Exception("缺少报价");
            }

            _db.Save(_rows, [], prices: new Dictionary<string, decimal> { { s, Trade.Number(price.Text) } });
            Reload();
        });
    }

    // “记一笔”表单。options 是存入账本的嘉信操作名，labels 是对应的中文，两个数组顺序必须一致。
    private Task Manual()
    {
        var form = new StackPanel { Spacing = 10 };
        var date = Input("交易日");
        date.Text = Market.Today().ToString("yyyy-MM-dd");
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
            ItemsSource = labels.Zip(options, (x, y) => x + "   " + y).ToArray(),
            SelectedIndex = 0
        };
        Field("交易类型", action);
        var code = Input("证券或完整合约", "SCHD 或 SCHD 12/18/2026 33.00 P");
        var qty = Input("数量 / 面值");
        var price = Input("成交价", "国债按每百美元报价");
        var fee = Input("手续费", "可留空");
        var cash = Input("含费净额（正数）", "买卖留空自动计算");
        var note = Input("备注");
        return Dialog("记一笔", form, "保存交易", () =>
        {
            var a = options[action.SelectedIndex];
            var s = Trade.Code(code.Text ?? "");
            var q = Trade.Number(qty.Text ?? "");
            var p = Trade.Number(price.Text ?? "");
            var f = Trade.Number(fee.Text ?? "");
            var side = Book.Side(a);
            if (a is "Wire Received" or "Wire Sent" or "Service Fee" or "Bank Interest")
            {
                s = "";
                q = p = 0;
            }

            if (side == 0 && !Book.Expiry(a))
            {
                q = p = 0;
            }

            var asset = new Position(s) { qty = q };
            if ((a.Contains(" to ") || Book.Expiry(a)) && asset.kind != "期权")
            {
                throw new Exception("请填写完整期权合约");
            }

            if (q < 0 || p < 0 || f < 0)
            {
                throw new Exception("数量、价格和费用必须为非负数");
            }

            // sign：付钱为 -1，收钱为 1。净额留空时，买卖按 单位数 × 价格 × 方向 − 手续费 计算。
            var sign = a is "Buy" or "Buy to Open" or "Buy to Close" or "Reinvest Shares" or "Wire Sent"
                or "Service Fee" or "NRA Tax Adj"
                ? -1
                : 1;
            var v = string.IsNullOrWhiteSpace(cash.Text)
                ? side != 0 ? asset.Units * p * sign - f : 0
                : Trade.Number(cash.Text) * sign;
            if (Book.Expiry(a) ? v != 0 : v * sign <= 0 || Trade.Money(v) == 0)
            {
                throw new Exception("请检查净额或成交价，到期净额应为零");
            }

            var t = new Trade(DateOnly.ParseExact(date.Text!, "yyyy-MM-dd"), a, s, q, p, Trade.Money(v),
                note.Text ?? "", "手记",
                Fee: string.IsNullOrWhiteSpace(fee.Text) ? null : Trade.Money(f));
            _db.Save(_rows, [t]);
            Reload();
            Go(2);
        });

        void Field(string title, Control c)
        {
            var name = Label(title);
            name.Width = 134;
            c.Width = 340;
            form.Children.Add(Line(name, c));
        }

        TextBox Input(string title, string hint = "")
        {
            var box = new TextBox { Watermark = hint };
            Field(title, box);
            return box;
        }
    }

    // 导入文件。quote=true 导入报价 CSV，否则导入交易。
    private async Task Import(bool quote)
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
            var prices = new Dictionary<string, decimal>();
            foreach (var r in Trade.Csv(path, "Symbol", "Price"))
            {
                var s = Trade.Code(r["Symbol"]);
                if (_book.assets.ContainsKey(s) && r["Price"] is not ("" or "--" or "N/A" or "-"))
                {
                    prices[s] = Trade.Number(r["Price"]);
                }
            }

            if (prices.Count == 0)
            {
                throw new Exception("没有匹配的报价");
            }

            await Dialog("持仓报价", Label($"更新 {prices.Count} 项，其余保留原报价"), "更新", () =>
            {
                _db.Save(_rows, [], prices: prices);
                Reload();
            });
            return;
        }

        // 过滤掉账本里已有的交易，让用户勾选确认。
        var incoming = Trade.Read(path);
        var added = Trade.NewRows(_rows, incoming);
        var fees = Trade.FeeUpdates(_rows, incoming);
        if (added.Count == 0 && fees.Count == 0)
        {
            await Message("导入交易", $"读取 {incoming.Count} 笔，无新增交易");
            return;
        }

        var panel = new StackPanel { Spacing = 9 };
        panel.Children.Add(Label($"待添加 {added.Count} 笔    已匹配 {incoming.Count - added.Count} 笔"));
        if (fees.Count > 0)
        {
            panel.Children.Add(Label($"将为 {fees.Count} 笔已有记录补填手续费"));
        }

        var list = new StackPanel();
        var checks = new List<CheckBox>();
        foreach (var t in added)
        {
            // 和某条手动记录的日期、代码、数量相同时默认不勾选，避免重复入账。
            var match = _rows.Any(r =>
                r.Day == t.Day && r.Symbol == t.Symbol && r.Source == "手记" && Math.Abs(t.Qty) == Math.Abs(r.Qty));
            var check = new CheckBox
            {
                IsChecked = !match,
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"{t.Day:yyyy-MM-dd}  {ActionName(t.Action)}  {t.Symbol}  {D(t.Qty)}   {F(t.Cash)}" +
                           (match ? "  · 核对手记" : "")
                }
            };
            list.Children.Add(check);
            checks.Add(check);
        }

        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 400 });
        await Dialog("确认导入", panel, "导入所选", () =>
        {
            var selected = added.Where((_, i) => checks[i].IsChecked == true).ToList();
            if (selected.Count == 0 && fees.Count == 0)
            {
                throw new Exception("未选中交易");
            }

            _db.Save(_rows, selected, fees: fees);
            Reload();
            Go(2);
        });
    }
}
