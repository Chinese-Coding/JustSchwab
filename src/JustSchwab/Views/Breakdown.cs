using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>汇总卡片的明细弹窗。</summary>
internal partial class MainWindow
{
    /// <summary>
    /// Unknown actions keep Schwab's original wording.
    /// </summary>
    private static string GetActionName(string action)
    {
        return action switch
        {
            "Buy" => "买入",
            "Sell" => "卖出",
            "Buy to Cover" => "买入回补",
            "Sell Short" => "卖空",
            "Buy to Open" => "买入开仓",
            "Sell to Open" => "卖出开仓",
            "Buy to Close" => "买入平仓",
            "Sell to Close" => "卖出平仓",
            "Wire Received" => "入金",
            "Wire Sent" => "出金",
            "MoneyLink Transfer" or "MoneyLink Deposit" or "MoneyLink Withdrawal" => "银行转账",
            "ACH Deposit" => "ACH 入金",
            "ACH Withdrawal" => "ACH 出金",
            "Cash Dividend" => "现金股息",
            "Qualified Dividend" => "合格股息",
            "Non-Qualified Div" => "非合格股息",
            "Reinvest Dividend" => "再投资股息",
            "Reinvest Shares" => "再投资买入",
            "Foreign Tax Paid" => "境外税",
            _ when TradeActions.IsDividendTax(action) => "预扣税",
            "Long Term Cap Gain" => "长期资本利得",
            "Short Term Cap Gain" => "短期资本利得",
            "Credit Interest" or "Bank Interest" => "利息",
            "Bond Interest" => "债券利息",
            "Margin Interest" => "融资利息",
            "Service Fee" => "服务费",
            "Promotional Award" => "奖励",
            "Journal" => "内部转账",
            "Matured" => "到期兑付",
            "Redemption" => "赎回",
            _ => TradeActions.IsOptionExpiration(action) ? "期权到期" : action
        };
    }

    /// <summary>
    /// 明细中的一行：左边说明，右边金额。isProfit=false 用于现金、估值等非盈亏金额，不按正负着色。
    /// </summary>
    private static Control CreateDetailLine(string text, decimal? value, bool bold = false, bool isProfit = true)
    {
        var line = new DockPanel { Margin = new Thickness(0, 4) };
        var amount = CreateLabel(FormatAmount(value), bold ? 16 : 14);
        amount.Foreground = value == null ? Muted : !isProfit ? Ink : value < 0 ? Loss : Green;
        var caption = CreateLabel(text, bold ? 15 : 13);
        caption.TextWrapping = TextWrapping.Wrap;
        caption.Margin = new Thickness(0, 0, 12, 0);
        if (bold)
        {
            amount.FontWeight = caption.FontWeight = FontWeight.SemiBold;
        }

        Dock(line, amount, Avalonia.Controls.Dock.Right);
        line.Children.Add(caption);
        return line;
    }

    /// <summary>逐笔平仓盈亏和分摊成本。</summary>
    private static Control CreateClosingLine(TradeClosing closing, bool showSymbol = false)
    {
        var trade = closing.Trade;
        var symbol = showSymbol ? trade.Symbol + "   " : "";
        return CreateDetailLine(
            $"{trade.TradeDate:yyyy-MM-dd}   {symbol}{GetActionName(trade.Action)}   × {FormatQuantity(closing.Quantity)}\n" +
            $"净额 {FormatAmount(trade.NetAmountInDollars)}    分摊成本 {FormatAmount(closing.Cost)}", closing.Gain);
    }

    /// <summary>
    /// 点击汇总卡片后弹窗的内容。income=true 显示股息及其他，false 显示已实现交易盈亏。
    /// </summary>
    private StackPanel BuildBreakdown(bool income)
    {
        var body = new StackPanel { Spacing = 10 };
        var total = CreateDetailLine("全部记录合计   /   USD", income ? _book.Income : _book.RealizedGain, true);
        body.Children.Add(total);
        var help = CreateLabel(income
            ? "股息按税前金额列示，再投资买入不重复计入收入。"
            : "盈亏 = 平仓净额 − 分摊成本。空头开仓收入记为负成本。", 13);
        help.Foreground = Muted;
        help.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(help);
        if (income)
        {
            foreach (var group in BreakdownReport.GroupByType(_book))
            {
                body.Children.Add(CreateDetailLine(group.Key, group.Total));
            }
        }

        var heading = CreateLabel("按证券汇总   ·   展开查看逐笔明细", 13);
        heading.Foreground = Muted;
        body.Children.Add(heading);
        if (income)
        {
            foreach (var group in BreakdownReport.GroupIncome(_book))
            {
                var lines = new StackPanel();
                foreach (var t in group.Items)
                {
                    lines.Children.Add(CreateDetailLine($"{t.TradeDate:yyyy-MM-dd}   {GetActionName(t.Action)}", t.NetAmountInDollars));
                }

                Section(group.Key, group.Total, lines);
            }
        }
        else
        {
            foreach (var group in BreakdownReport.GroupClosings(_book))
            {
                var lines = new StackPanel { Spacing = 6 };
                foreach (var c in group.Items)
                {
                    lines.Children.Add(CreateClosingLine(c));
                }

                Section(group.Key, group.Total, lines);
            }
        }

        if (!body.Children.OfType<Expander>().Any())
        {
            body.Children.Add(CreateLabel("暂无记录"));
        }

        return body;

        // 按证券分组的可折叠区块。
        void Section(string code, decimal sum, StackPanel lines)
        {
            var name = code == "" ? "账户其他收支" : code;
            body.Children.Add(new Expander
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Header = $"{name}    ·    {lines.Children.Count} 笔    /    {FormatAmount(sum)} USD",
                Content = lines
            });
        }
    }
}
