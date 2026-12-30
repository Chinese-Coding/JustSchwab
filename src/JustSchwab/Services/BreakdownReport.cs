using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>按收入类型或证券汇总的金额及对应明细。</summary>
internal record BreakdownGroup<T>(string Key, decimal Total, List<T> Items);

/// <summary>账户收入和已实现交易盈亏的分组明细。</summary>
internal static class BreakdownReport
{
    /// <summary>按收入类型列示税前股息、税款及其他收支。</summary>
    public static List<BreakdownGroup<Trade>> ByType(Book book) =>
        Group(book.distributions, IncomeType, t => t.Cash);

    /// <summary>按证券列出税后分配，最近发生的在前。</summary>
    public static List<BreakdownGroup<Trade>> Income(Book book) =>
        Group(Enumerable.Reverse(book.distributions), t => t.Symbol, t => t.Cash);

    /// <summary>按证券列出平仓盈亏，最近平仓的在前。</summary>
    public static List<BreakdownGroup<Book.Closing>> Closings(Book book) =>
        Group(Enumerable.Reverse(book.closings), c => c.Trade.Symbol, c => c.Gain);

    /// <summary>分组与明细均按输入中的首次出现顺序排列。</summary>
    private static List<BreakdownGroup<T>> Group<T>(IEnumerable<T> rows, Func<T, string> key, Func<T, decimal> amount)
    {
        var result = new List<BreakdownGroup<T>>();
        foreach (var group in rows.GroupBy(key))
        {
            result.Add(new BreakdownGroup<T>(group.Key, group.Sum(amount), [.. group]));
        }

        return result;
    }

    /// <summary>将嘉信操作映射到收入明细类别。</summary>
    private static string IncomeType(Trade trade) => trade.Action switch
    {
        _ when Book.Dividend(trade.Action) => "税前股息",
        _ when Book.DividendTax(trade.Action) => "股息扣税",
        "Long Term Cap Gain" or "Short Term Cap Gain" => "资本利得分配",
        "Service Fee" => "服务费",
        "Promotional Award" => "奖励",
        _ => "利息"
    };
}
