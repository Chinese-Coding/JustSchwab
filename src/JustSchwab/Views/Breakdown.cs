using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using JustSchwab.Models;

namespace JustSchwab.Views;

internal partial class MainWindow
{
    private static string IncomeType(Trade t)
    {
        return t.Action switch
        {
            "Qualified Dividend" or "Cash Dividend" or "Reinvest Dividend" or "Non-Qualified Div" => "税前股息",
            "NRA Tax Adj" or "NRA Tax" or "NRA Withholding" or "Foreign Tax Paid" => "股息扣税",
            "Long Term Cap Gain" or "Short Term Cap Gain" => "资本利得分配",
            "Service Fee" => "服务费",
            "Promotional Award" => "奖励",
            _ => "利息"
        };
    }

    private static Control DetailLine(string text, decimal value, bool bold = false)
    {
        var line = new DockPanel { Margin = new Thickness(0, 4) };
        var amount = Label(F(value), bold ? 16 : 14);
        amount.Foreground = value < 0 ? Loss : Green;
        var caption = Label(text, bold ? 15 : 13);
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

    private StackPanel Breakdown(bool income)
    {
        var body = new StackPanel { Spacing = 10 };
        var total = DetailLine("全部记录合计   /   USD", income ? _book.income : _book.real, true);
        body.Children.Add(total);
        var help = Label(income
            ? "股息按税前金额列示，再投资买入不重复计入收入。"
            : "盈亏 = 平仓净额 − 分摊成本。空头开仓收入记为负成本。", 13);
        help.Foreground = Muted;
        help.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(help);
        if (income)
        {
            foreach (var group in _book.distributions.GroupBy(IncomeType))
            {
                body.Children.Add(DetailLine(group.Key, group.Sum(t => t.Cash)));
            }
        }

        var heading = Label("按证券汇总   ·   展开查看逐笔明细", 13);
        heading.Foreground = Muted;
        body.Children.Add(heading);
        if (income)
        {
            foreach (var group in _book.distributions.AsEnumerable().Reverse().GroupBy(t => t.Symbol))
            {
                var lines = new StackPanel();
                foreach (var t in group)
                {
                    lines.Children.Add(DetailLine($"{t.Day:yyyy-MM-dd}   {IncomeType(t)}   {t.Action}", t.Cash));
                }

                Section(group.Key, group.Sum(t => t.Cash), lines);
            }
        }
        else
        {
            foreach (var group in _book.closings.AsEnumerable().Reverse().GroupBy(c => c.Trade.Symbol))
            {
                var lines = new StackPanel { Spacing = 6 };
                foreach (var c in group)
                {
                    var t = c.Trade;
                    lines.Children.Add(DetailLine(
                        $"{t.Day:yyyy-MM-dd}   {t.Action}   × {D(c.Quantity)}\n净额 {F(t.Cash)}    分摊成本 {F(c.Cost)}",
                        c.Gain));
                }

                Section(group.Key, group.Sum(c => c.Gain), lines);
            }
        }

        if (!body.Children.OfType<Expander>().Any())
        {
            body.Children.Add(Label("暂无记录"));
        }

        return body;

        void Section(string code, decimal sum, StackPanel lines)
        {
            var name = code == "" ? "账户其他收支" : code;
            body.Children.Add(new Expander
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Header = $"{name}    ·    {lines.Children.Count} 笔    /    {F(sum)} USD",
                Content = lines
            });
        }
    }
}
