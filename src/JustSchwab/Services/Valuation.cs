using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>
/// 某个月末的账本。
/// </summary>
/// <param name="End">月末日期。</param>
/// <param name="Book">累计到这个月末的账本。</param>
/// <param name="IsCurrent">这个月是否还没过完；是则估值用当前报价。</param>
internal record MonthBook(DateOnly End, Book Book, bool IsCurrent)
{
    /// <summary>
    /// 月末仍有数量的持仓。
    /// </summary>
    public List<Position> Holdings => Book.GetOpenPositions();

    /// <summary>
    /// 缺价格的持仓。
    /// </summary>
    /// <param name="price">按代码取价，查不到返回 null。</param>
    /// <returns>查不到价格的持仓。</returns>
    public List<Position> FindUnpricedPositions(Func<string, decimal?> price) => [.. Holdings.Where(p => price(p.Symbol) == null)];

    /// <summary>
    /// 月末账户估值。
    /// </summary>
    /// <param name="price">按代码取价，查不到返回 null。</param>
    /// <returns>缺价格或有待核对项时返回 null。</returns>
    public decimal? CalculateValue(Func<string, decimal?> price) => Valuation.CalculateAccountValue(Book, price);
}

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
