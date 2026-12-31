using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Utilities;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Services;

/// <summary>
/// 某个代码缺少收盘价的月末。
/// </summary>
/// <param name="Code">账本里的代码。</param>
/// <param name="Ticker">查询用的代码；null 表示无法自动查询，只能手填。</param>
/// <param name="MonthEnds">缺价格的月末日期。</param>
internal record MissingClose(string Code, string? Ticker, List<DateOnly> MonthEnds);

/// <summary>
/// 一次补齐的结果。
/// </summary>
/// <param name="Filled">保存的价格个数。</param>
/// <param name="Failed">查询或保存失败的代码和原因。</param>
internal record FillResult(int Filled, List<string> Failed);

/// <summary>
/// 补齐过去各月末的收盘价：找出缺哪些、查询、保存。不涉及界面。
/// </summary>
internal sealed class HistoryFill(ILogger<HistoryFill> logger)
{
    /// <summary>查询起点比最早的月末提前几天，避免月末是周末或节假日时漏掉最后一个交易日。</summary>
    private const int LookbackDays = 10;

    /// <summary>
    /// 按代码汇总过去哪些月末还缺收盘价。
    /// </summary>
    /// <param name="rows">全部交易，必须按日期排序。</param>
    /// <param name="today">今天的日期，本月不需要历史价格。</param>
    /// <param name="priceAt">返回某个月末的取价函数。</param>
    /// <returns>每个缺价格的代码一项。</returns>
    public static List<MissingClose> FindMissing(
        IReadOnlyList<Trade> rows, DateOnly today,
        Func<MonthBook, Func<string, decimal?>> priceAt
    )
    {
        var missing = new Dictionary<string, MissingClose>();
        foreach (var month in Valuation.BuildMonthlyBooks(rows, today))
        {
            // 本月用当前报价，不需要历史价格。
            if (month.IsCurrent)
            {
                continue;
            }

            foreach (var position in month.FindUnpricedPositions(priceAt(month)))
            {
                if (!missing.TryGetValue(position.Symbol, out var item))
                {
                    var ticker = Market.GetTickerSymbol(position.Kind, position.Symbol, true);
                    item = new MissingClose(position.Symbol, ticker, []);
                    missing.Add(position.Symbol, item);
                }

                item.MonthEnds.Add(month.End);
            }
        }

        return [.. missing.Values];
    }

    /// <summary>按代码和月份计数，同一证券缺两个月的价格时算两项。</summary>
    public static int CountMissingPrices(IReadOnlyList<Trade> rows, DateOnly today,
        Func<MonthBook, Func<string, decimal?>> priceAt)
    {
        var missing = FindMissing(rows, today, priceAt);
        return missing.Sum(item => item.MonthEnds.Count);
    }

    /// <summary>保留手工编辑过的价格，空白表示删除。未修改的价格保留原来源。</summary>
    public static List<(string, DateOnly, decimal?)> GetPriceChanges(
        DateOnly end, IReadOnlyDictionary<string, string?> inputs, Func<string, decimal?> saved
    )
    {
        var changes = new List<(string, DateOnly, decimal?)>();
        foreach (var (code, text) in inputs)
        {
            decimal? price = string.IsNullOrWhiteSpace(text) ? null : NumberParser.Parse(text);
            if (price != saved(code))
            {
                changes.Add((code, end, price));
            }
        }

        return changes;
    }

    /// <summary>
    /// 逐个代码查询，查到一个就保存一个。
    /// 价格必须来自当月最后一个交易日，否则留空待手填。
    /// </summary>
    /// <param name="store">保存价格的账本。</param>
    /// <param name="queries">要查询的代码，Ticker 都不能为 null。</param>
    /// <param name="fetch">按代码和日期区间取日收盘价。</param>
    /// <param name="gap">两次请求的间隔。</param>
    /// <param name="cancelled">返回 true 时尽快停止。</param>
    /// <param name="progress">报告正在查的代码和序号（从 1 开始）。</param>
    /// <returns>保存的价格个数和失败的代码。</returns>
    public async Task<FillResult> FillAsync(
        Store store,
        IReadOnlyList<MissingClose> queries,
        Func<string, DateOnly, DateOnly, Task<Dictionary<DateOnly, decimal>>> fetch,
        TimeSpan gap,
        Func<bool> cancelled,
        Action<string, int> progress
    )
    {
        var failed = new List<string>();
        var filled = 0;
        var from = queries.Min(q => q.MonthEnds.Min()).AddDays(-LookbackDays);
        var to = queries.Max(q => q.MonthEnds.Max());
        logger.LogInformation("开始补齐历史价格：{Count} 个代码，{From:yyyy-MM-dd} 至 {To:yyyy-MM-dd}", queries.Count, from, to);

        // SPY 每个交易日都有成交，用它确定各月最后一个交易日，不用自己维护节假日表。
        var calendar = await fetch("SPY", from, to);
        var tradingDays = calendar.Keys;
        logger.LogInformation("SPY 交易日查询完成：{Days} 天", tradingDays.Count);
        var lastDays = new Dictionary<DateOnly, DateOnly>();
        foreach (var day in tradingDays.Order())
        {
            lastDays[Valuation.GetMonthEnd(day)] = day;
        }

        for (var i = 0; i < queries.Count && !cancelled(); i++)
        {
            var (code, ticker, monthEnds) = queries[i];
            await Task.Delay(gap);
            if (cancelled())
            {
                break;
            }

            progress(code, i + 1);
            try
            {
                var firstDay = monthEnds.Min().AddDays(-LookbackDays);
                var lastDate = monthEnds.Max();
                var bars = await fetch(ticker!, firstDay, lastDate);
                logger.LogInformation("历史日线查询完成：{Symbol}，{Days} 天", code, bars.Count);
                if (cancelled())
                {
                    break;
                }

                var found = new List<(string, DateOnly, decimal?)>();
                foreach (var monthEnd in monthEnds)
                {
                    if (lastDays.TryGetValue(monthEnd, out var lastDay) && bars.TryGetValue(lastDay, out var close))
                    {
                        found.Add((code, monthEnd, close));
                    }
                }

                store.SaveCloses(found, "Massive");
                filled += found.Count;
                logger.LogInformation("历史价格保存完成：{Symbol}，需要 {Required} 个，查到 {Found} 个",
                    code, monthEnds.Count, found.Count);
            }
            catch (Exception e)
            {
                logger.LogFailure($"历史价格补齐失败：{code}", e);
                failed.Add(code + "  " + e.Message);
            }
        }

        logger.LogInformation("补齐历史价格{Status}：保存 {Filled} 个价格，{Failed} 个代码失败",
            cancelled() ? "中止" : "结束", filled, failed.Count);
        return new FillResult(filled, failed);
    }
}
