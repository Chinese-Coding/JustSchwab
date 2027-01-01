using Avalonia.Controls;
using Avalonia.Layout;
using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.Utilities;

namespace JustSchwab.Views;

internal partial class MainWindow
{
    /// <summary>月度和年度共用的收支、盈亏与估值明细。</summary>
    private StackPanel BuildPeriodDetails(MonthlyReportRow row)
    {
        var details = MonthlyReport.BuildDetails(row, CreatePriceLookup);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(CreateLabel("金额单位 USD   ·   展开查看明细", 13));
        if (row.Month.Book.Issues.Count > 0 || row.Opening.Book.Issues.Count > 0)
        {
            body.Children.Add(CreateLabel("账本有待核对项，相关估值和收益暂不可用。", 13));
        }

        AddSection("净入金", row.NetDeposit, () => TradeLines(details.Transfers));
        AddSection("已实现交易盈亏", row.Realized,
            () => details.Closings.Select(c => CreateClosingLine(c, true)));
        AddSection("股息及其他", row.Income, () => TradeLines(details.Distributions));
        AddSection("已实现合计", row.RealizedTotal, () =>
        [
            CreateDetailLine("已实现交易盈亏", row.Realized),
            CreateDetailLine("股息及其他", row.Income)
        ]);
        AddSection("未实现盈亏变动", row.UnrealizedChange, () => details.Holdings.Select(CreateHoldingChangeLine));
        AddSection("本期总盈亏", row.TotalProfit, () =>
        [
            CreateDetailLine("已实现合计", row.RealizedTotal),
            CreateDetailLine("未实现盈亏变动", row.UnrealizedChange)
        ]);
        AddSection("期末现金", row.Cash, CashLines);
        AddSection("手续费", row.Fees, () => TradeLines(details.Fees, true));
        AddSection("期末估值", row.Value, ValueLines);
        AddExpander("收益率", row.Rate?.ToString("P2") ?? "—", () =>
        [
            CreateLabel("按出入金日期和金额加权计算，本期收益率不年化。", 13),
            CreateDetailLine("期初估值", row.OpeningValue),
            CreateDetailLine("期末估值", row.Value),
            .. TradeLines(details.Transfers)
        ]);
        return body;

        IEnumerable<Control> CashLines()
        {
            yield return CreateDetailLine("期初现金", row.Opening.Book.Cash);
            foreach (var line in TradeLines(row.Trades))
            {
                yield return line;
            }
        }

        IEnumerable<Control> ValueLines()
        {
            yield return CreateDetailLine("期末现金", row.Cash);
            foreach (var change in details.Holdings)
            {
                if (change.Closing is { } holding)
                {
                    yield return CreateDetailLine($"{change.Symbol}   × {FormatQuantity(holding.Position.Quantity)}", holding.Value);
                }
            }
        }

        void AddSection(string name, decimal? amount, Func<IEnumerable<Control>> lines) =>
            AddExpander(name, FormatAmount(amount), lines);

        // 全年现金流水可能很多，首次展开时再生成控件。
        void AddExpander(string name, string value, Func<IEnumerable<Control>> lines)
        {
            var section = new Expander
            {
                Header = $"{name}    ·    {value}",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            section.Expanding += (_, _) =>
            {
                if (section.Content != null)
                {
                    return;
                }

                var panel = new StackPanel { Spacing = 4 };
                panel.Children.AddRange(lines());
                if (panel.Children.Count == 0)
                {
                    panel.Children.Add(CreateLabel("暂无记录", 13));
                }

                section.Content = panel;
            };
            body.Children.Add(section);
        }
    }

    /// <summary>逐笔显示现金净额或已记录的手续费。</summary>
    private static IEnumerable<Control> TradeLines(IEnumerable<Trade> trades, bool fees = false)
    {
        foreach (var trade in trades)
        {
            var amount = fees ? MoneyConverter.ConvertCentsToDollars(trade.FeeInCents!.Value) : trade.NetAmountInDollars;
            yield return CreateDetailLine($"{trade.TradeDate:yyyy-MM-dd}   {trade.Symbol}   {GetActionName(trade.Action)}", amount);
        }
    }

    /// <summary>右侧为期间变动，下方为相对剩余成本的浮盈亏及比例。</summary>
    private static Control CreateHoldingChangeLine(HoldingChange change)
    {
        var start = change.Opening == null ? "无持仓" : FormatAmount(change.Opening.Floating);
        var end = change.Closing == null ? "已清仓"
            : change.Closing.Price == null ? "缺价格"
            : $"{FormatAmount(change.Closing.Floating)}  ({change.Closing.Return?.ToString("P2") ?? "—"})";
        return CreateDetailLine($"{change.Symbol}   ·   本期变动\n期初浮盈亏 {start}    期末浮盈亏 {end}", change.Change);
    }
}
