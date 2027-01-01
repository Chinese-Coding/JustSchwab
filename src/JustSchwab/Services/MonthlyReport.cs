using JustSchwab.Models;
using JustSchwab.Utilities;

namespace JustSchwab.Services;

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
    /// <param name="IsCurrent">该时点是否采用当前报价。</param>
    private record Opening(Book Book, decimal? Value, DateOnly End, bool IsCurrent);

    /// <summary>
    /// 生成月度汇总表。
    /// </summary>
    /// <param name="rows">全部交易，必须按日期排序。</param>
    /// <param name="today">今天的日期。</param>
    /// <param name="priceAt">返回某个月末的取价函数。</param>
    /// <returns>按显示顺序排列：每年一行合计，下面是这一年的各月，新的在前。</returns>
    public static List<MonthlyReportRow> Build(
        IReadOnlyList<Trade> rows, DateOnly today, Func<MonthBook, Func<string, decimal?>> priceAt
    )
    {
        var result = new List<MonthlyReportRow>();
        // 第一个月之前账户是空的。
        var previous = new Opening(new Book([]), 0m, DateOnly.MinValue, false);
        foreach (var year in Valuation.BuildMonthlyBooks(rows, today).GroupBy(m => m.End.Year))
        {
            var yearOpening = previous;
            var block = new List<MonthlyReportRow>();
            foreach (var month in year)
            {
                var value = month.CalculateValue(priceAt(month));
                var start = previous.End == DateOnly.MinValue ? Valuation.GetMonthEnd(month.End.AddMonths(-1)) : previous.End;
                List<Trade> trades = [.. rows.Where(t => t.TradeDate > start && t.TradeDate <= month.End)];
                block.Add(CreateRow(month, false, previous with { End = start }, value, trades, today));
                previous = new Opening(month.Book, value, month.End, month.IsCurrent);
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
    private static MonthlyReportRow CreateRow(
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
        return new MonthlyReportRow(
            month, isYear, netDeposit, after.RealizedGain - before.RealizedGain,
            after.Income - before.Income, after.Cash, fees, endValue, new MonthBook(opening.End, before, opening.IsCurrent),
            opening.Value, trades, rate
        );
    }

    /// <summary>从累计账本截取本期明细，平仓成本沿用完整交易历史。</summary>
    public static PeriodDetails BuildDetails(MonthlyReportRow row, Func<MonthBook, Func<string, decimal?>> priceAt)
    {
        var before = row.Opening.Book;
        var after = row.Month.Book;
        var opening = Portfolio.GetHoldings(before, priceAt(row.Opening));
        var closing = Portfolio.GetHoldings(after, priceAt(row.Month));
        var previous = opening.ToDictionary(h => h.Position.Symbol);
        var changes = new List<HoldingChange>();
        foreach (var holding in closing)
        {
            var symbol = holding.Position.Symbol;
            previous.Remove(symbol, out var start);
            changes.Add(new HoldingChange(symbol, start, holding));
        }

        // 已清仓证券也要抵消期初的浮盈浮亏。
        foreach (var (symbol, start) in previous)
        {
            changes.Add(new HoldingChange(symbol, start, null));
        }

        return new PeriodDetails(
            after.Transfers.Skip(before.Transfers.Count),
            after.Closings.Skip(before.Closings.Count),
            after.Distributions.Skip(before.Distributions.Count),
            // 手续费为 0 的流水对合计没有贡献，不列入明细。
            row.Trades.Where(t => t.FeeInCents.GetValueOrDefault() != 0),
            changes);
    }
}
