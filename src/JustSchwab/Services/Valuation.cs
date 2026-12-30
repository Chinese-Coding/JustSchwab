using JustSchwab.Models;

namespace JustSchwab.Services;

// 某个月末的账本。Current 表示这个月还没过完，估值用当前报价。
internal record MonthBook(DateOnly End, Book Book, bool Current)
{
    public List<Position> Holdings => [.. Book.assets.Values.Where(p => p.qty != 0)];

    // 缺价格的持仓。
    public List<Position> Missing(Func<string, decimal?> price) => [.. Holdings.Where(p => price(p.code) == null)];

    // 账户估值 = 现金 + 持仓市值。缺价格或账本有待核对项时返回 null。
    public decimal? Value(Func<string, decimal?> price) =>
        Book.issues.Count > 0 || Missing(price).Count > 0
            ? null
            : Book.cash + Holdings.Sum(p => p.Units * price(p.code)!.Value);
}

internal static class Valuation
{
    /// <summary>
    /// 返回这个月的最后一天的日期. 实际上就是这一天的, 年, 月, 和这个月的天数, 拼接起来得到的
    /// </summary>
    public static DateOnly MonthEnd(DateOnly day) =>
        new(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));

    /// <summary>
    /// 给每个月末生成一份累计账本，内容是从第一笔交易算到那个月底的全部流水. 类似一种前缀和的形式
    /// </summary>
    /// <param name="rows">rows 必须按日期排序</param>
    /// <param name="today"></param>
    /// <returns></returns>
    public static List<MonthBook> Months(IReadOnlyList<Trade> rows, DateOnly today)
    {
        var months = new List<MonthBook>();
        if (rows.Count == 0)
        {
            return months;
        }

        // 获取
        var last = MonthEnd(rows[^1].Day > today ? rows[^1].Day : today);
        // 获取交易列表里面的一天所在月份的最后一天, 把数据添加到 moths 之后, 再跳转到下个月的最后一天.
        for (var end = MonthEnd(rows[0].Day); end <= last; end = MonthEnd(end.AddDays(1)))
        {
            var current = end >= today;
            // 过去的月份不查期权过期：到期流水常在下月初才入账，今天的账本已经查过。
            months.Add(
                new MonthBook(
                    end,
                    new Book(rows.TakeWhile(t => t.Day <= end), current ? today : DateOnly.MinValue),
                    current
                )
            );
        }

        return months;
    }
}
