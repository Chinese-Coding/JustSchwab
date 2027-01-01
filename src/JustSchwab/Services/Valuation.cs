using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>
/// 账户估值和按月切分账本。
/// </summary>
internal static class Valuation
{
    /// <summary>
    /// 账户估值 = 现金 + 持仓市值。
    /// </summary>
    /// <param name="book">要估值的账本。</param>
    /// <param name="price">按代码取价，查不到返回 null。</param>
    /// <returns>缺价格或账本有待核对项时返回 null，避免给出错误数字。</returns>
    public static decimal? CalculateAccountValue(Book book, Func<string, decimal?> price)
    {
        if (book.Issues.Count > 0)
        {
            return null;
        }

        var total = book.Cash;
        foreach (var position in book.GetOpenPositions())
        {
            if (position.CalculateMarketValue(price(position.Symbol)) is not { } value)
            {
                return null;
            }

            total += value;
        }

        return total;
    }

    /// <summary>某项金额占账户估值的比例。估值缺失或不为正时返回 null。</summary>
    public static decimal? CalculateAccountShare(decimal? amount, decimal? accountValue) =>
        accountValue > 0 ? amount / accountValue : null;

    /// <summary>资产占比图最多分几块，再多颜色和图例就难以分辨。</summary>
    public const int MaxAllocationSlices = 8;

    /// <summary>
    /// 把现金和持仓市值分成占比图的各块，金额从大到小。只计正值：负现金和空头市值无法画进饼图。
    /// 证券过多时，较小的持仓合并为排在最后的“其他”，现金始终单列。
    /// </summary>
    public static List<AllocationSlice> BuildAllocationSlices(decimal cash, IEnumerable<HoldingRow> holdings)
    {
        var parts = new List<(string Name, decimal Value)>();
        foreach (var holding in holdings)
        {
            if (holding.Value is { } value && value > 0)
            {
                parts.Add((holding.Position.Symbol, value));
            }
        }

        parts.Sort((left, right) => right.Value.CompareTo(left.Value));
        var others = 0m;
        var room = cash > 0 ? MaxAllocationSlices - 1 : MaxAllocationSlices;
        if (parts.Count > room)
        {
            // 留一块给“其他”。
            var kept = room - 1;
            for (var i = kept; i < parts.Count; i++)
            {
                others += parts[i].Value;
            }

            parts.RemoveRange(kept, parts.Count - kept);
        }

        if (cash > 0)
        {
            parts.Add(("现金", cash));
            parts.Sort((left, right) => right.Value.CompareTo(left.Value));
        }

        if (others > 0)
        {
            parts.Add(("其他", others));
        }

        var total = 0m;
        foreach (var part in parts)
        {
            total += part.Value;
        }

        var slices = new List<AllocationSlice>();
        foreach (var part in parts)
        {
            slices.Add(new AllocationSlice(part.Name, part.Value, part.Value / total));
        }

        return slices;
    }

    /// <summary>
    /// 从一份报价表取价的函数。
    /// </summary>
    /// <param name="quotes">代码到报价。</param>
    /// <returns>查不到返回 null 的取价函数。</returns>
    public static Func<string, decimal?> CreatePriceLookup(IReadOnlyDictionary<string, decimal> quotes) =>
        code => quotes.TryGetValue(code, out var quote) ? quote : null;

    /// <summary>
    /// 某个月末的取价函数：本月用当前报价，过去的月份用历史收盘价。
    /// </summary>
    /// <param name="month">要估值的月份。</param>
    /// <param name="quotes">当前报价。</param>
    /// <param name="closes">历史收盘价。</param>
    /// <returns>按代码取价的函数，查不到返回 null。</returns>
    public static Func<string, decimal?> CreateMonthPriceLookup(
        MonthBook month,
        IReadOnlyDictionary<string, decimal> quotes,
        IReadOnlyDictionary<(string, DateOnly), decimal> closes
    )
    {
        return month.IsCurrent
            ? CreatePriceLookup(quotes)
            : code => closes.TryGetValue((code, month.End), out var close) ? close : null;
    }

    /// <summary>
    /// 返回这个月的最后一天的日期. 实际上就是这一天的, 年, 月, 和这个月的天数, 拼接起来得到的
    /// </summary>
    public static DateOnly GetMonthEnd(DateOnly day) =>
        new(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));

    /// <summary>
    /// 给每个月末生成一份累计账本，内容是从第一笔交易算到那个月底的全部流水. 类似一种前缀和的形式
    /// </summary>
    /// <param name="rows">rows 必须按日期排序</param>
    /// <param name="today"></param>
    /// <returns></returns>
    public static List<MonthBook> BuildMonthlyBooks(IReadOnlyList<Trade> rows, DateOnly today)
    {
        var months = new List<MonthBook>();
        if (rows.Count == 0)
        {
            return months;
        }

        // 账本可能录了未来日期的交易，月份要覆盖到它。
        var last = GetMonthEnd(rows[^1].TradeDate > today ? rows[^1].TradeDate : today);
        // 从第一笔交易的月末开始, 把数据添加到 months 之后, 再跳转到下个月的最后一天.
        for (var end = GetMonthEnd(rows[0].TradeDate); end <= last; end = GetMonthEnd(end.AddDays(1)))
        {
            var current = end >= today;
            // 过去的月份不查期权过期：到期流水常在下月初才入账，今天的账本已经查过。
            months.Add(
                new MonthBook(
                    end,
                    new Book(rows.TakeWhile(t => t.TradeDate <= end), current ? today : DateOnly.MinValue),
                    current
                )
            );
        }

        return months;
    }
}
