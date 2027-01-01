using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>账户收入和已实现交易盈亏的分组明细。</summary>
internal static class BreakdownReport
{
    /// <summary>按收入类型列示税前股息、税款及其他收支。</summary>
    public static List<BreakdownGroup<Trade>> GroupByType(Book book) =>
        Group(book.Distributions, GetIncomeType, t => t.NetAmountInDollars);

    /// <summary>按证券列出税后分配，最近发生的在前。</summary>
    public static List<BreakdownGroup<Trade>> GroupIncome(Book book) =>
        GroupBySymbol(Enumerable.Reverse(book.Distributions));

    /// <summary>按证券汇总流水净额，分组与明细保持输入顺序。</summary>
    public static List<BreakdownGroup<Trade>> GroupBySymbol(IEnumerable<Trade> trades) =>
        Group(trades, t => t.Symbol, t => t.NetAmountInDollars);

    /// <summary>按证券列出平仓盈亏，最近平仓的在前。</summary>
    public static List<BreakdownGroup<TradeClosing>> GroupClosings(Book book) =>
        GroupClosingsBySymbol(Enumerable.Reverse(book.Closings));

    /// <summary>按证券汇总平仓盈亏，分组与明细保持输入顺序。</summary>
    public static List<BreakdownGroup<TradeClosing>> GroupClosingsBySymbol(IEnumerable<TradeClosing> closings) =>
        Group(closings, c => c.Trade.Symbol, c => c.Gain);

    /// <summary>分组与明细均按输入中的首次出现顺序排列。</summary>
    private static List<BreakdownGroup<T>> Group<T>(IEnumerable<T> rows, Func<T, string> key, Func<T, decimal> amount)
    {
        return [.. rows.GroupBy(key).Select(group => new BreakdownGroup<T>(group.Key, group.Sum(amount), [.. group]))];
    }

    /// <summary>将嘉信操作映射到收入明细类别。</summary>
    private static string GetIncomeType(Trade trade) => trade.Action switch
    {
        _ when TradeActions.IsDividend(trade.Action) => "税前股息",
        _ when TradeActions.IsDividendTax(trade.Action) => "股息扣税",
        "Long Term Cap Gain" or "Short Term Cap Gain" => "资本利得分配",
        "Service Fee" => "服务费",
        "Promotional Award" => "奖励",
        _ => "利息"
    };
}
