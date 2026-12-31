using JustSchwab.Models;
using JustSchwab.Utilities;

namespace JustSchwab.Services;

/// <summary>
/// 月度汇总表里的一行。
/// </summary>
/// <param name="Month">这一行对应的月末账本；全年合计行是这一年的最后一个月。</param>
/// <param name="IsYear">是否为全年合计行。</param>
/// <param name="NetDeposit">期间净入金。</param>
/// <param name="Realized">期间已实现交易盈亏。</param>
/// <param name="Income">期间股息及其他。</param>
/// <param name="Cash">期末现金。</param>
/// <param name="Fees">期间手续费；没有任何手续费记录时为 null。</param>
/// <param name="Value">期末账户估值；缺价格或有待核对项时为 null。</param>
/// <param name="TotalProfit">期末估值减期初估值，再扣除期间净入金。</param>
/// <param name="Rate">期间收益率，不年化；无法计算时为 null。</param>
internal record ReportRow(
    MonthBook Month,
    bool IsYear,
    decimal NetDeposit,
    decimal Realized,
    decimal Income,
    decimal Cash,
    decimal? Fees,
    decimal? Value,
    decimal? TotalProfit,
    double? Rate
)
{
    /// <summary>当期已实现交易盈亏和税后分配之和。</summary>
    public decimal RealizedTotal => Realized + Income;

    /// <summary>扣除已实现部分，跨月平仓时抵消期初已有的浮盈浮亏。</summary>
    public decimal? UnrealizedChange => TotalProfit - RealizedTotal;
}

/// <summary>
/// 计算月度汇总页的数字，不涉及界面。
/// </summary>
internal static class MonthlyReport
{
    /// <summary>
    /// 期初状态。
    /// </summary>
    /// <param name="Book">上一段结束时的账本。</param>
    /// <param name="Value">上一段结束时的账户估值。</param>
    /// <param name="End">上一段结束的日期。</param>
    private record Opening(Book Book, decimal? Value, DateOnly End);

    /// <summary>
    /// 生成月度汇总表。
    /// </summary>
    /// <param name="rows">全部交易，必须按日期排序。</param>
    /// <param name="today">今天的日期。</param>
    /// <param name="priceAt">返回某个月末的取价函数。</param>
    /// <returns>按显示顺序排列：每年一行合计，下面是这一年的各月，新的在前。</returns>
    public static List<ReportRow> Build(
        IReadOnlyList<Trade> rows, DateOnly today, Func<MonthBook, Func<string, decimal?>> priceAt
    )
    {
        var result = new List<ReportRow>();
        // 第一个月之前账户是空的。
        var previous = new Opening(new Book([]), 0m, DateOnly.MinValue);
        foreach (var year in Valuation.BuildMonthlyBooks(rows, today).GroupBy(m => m.End.Year))
        {
            var yearOpening = previous;
            var block = new List<ReportRow>();
            foreach (var month in year)
            {
                var value = month.CalculateValue(priceAt(month));
                var start = previous.End == DateOnly.MinValue ? month.End.AddMonths(-1) : previous.End;
                List<Trade> trades = [.. rows.Where(t => t.TradeDate > start && t.TradeDate <= month.End)];
                block.Add(CreateRow(month, false, previous with { End = start }, value, trades, today));
                previous = new Opening(month.Book, value, month.End);
            }

            var yearStart = new DateOnly(year.Key - 1, 12, 31);
            List<Trade> yearTrades = [.. rows.Where(t => t.TradeDate.Year == year.Key)];
            block.Add(CreateRow(year.Last(), true, yearOpening with { End = yearStart }, previous.Value, yearTrades, today));
            block.Reverse();
            result.InsertRange(0, block);
        }

        return result;
    }

    /// <summary>
    /// 计算一段时间的数字：期末账本减期初账本。
    /// </summary>
    /// <param name="month">期末所在的月份。</param>
    /// <param name="isYear">是否为全年合计行。</param>
    /// <param name="opening">期初状态，End 是这段时间开始前的那一天。</param>
    /// <param name="endValue">期末账户估值。</param>
    /// <param name="trades">这段时间内的交易。</param>
    /// <param name="today">今天的日期。</param>
    /// <returns>汇总表里的一行。</returns>
    private static ReportRow CreateRow(
        MonthBook month, bool isYear, Opening opening, decimal? endValue, List<Trade> trades, DateOnly today
    )
    {
        var before = opening.Book;
        var after = month.Book;
        // 本月还没过完，收益率算到今天。
        var end = month.IsCurrent ? today : month.End;
        var rate = opening.Value is { } startValue && endValue is { } value
            ? Returns.CalculatePeriodReturn(after.Transfers, startValue, value, opening.End, end)
            : null;
        // 一笔手续费记录都没有时给 null，避免误读为零。
        decimal? fees = trades.All(t => t.FeeInCents == null) ? null : MoneyConverter.ConvertCentsToDollars(trades.Sum(t => t.FeeInCents ?? 0));
        var netDeposit = after.NetDeposits - before.NetDeposits;
        return new ReportRow(
            month, isYear, netDeposit, after.RealizedGain - before.RealizedGain,
            after.Income - before.Income, after.Cash, fees, endValue, endValue - opening.Value - netDeposit, rate
        );
    }
}
