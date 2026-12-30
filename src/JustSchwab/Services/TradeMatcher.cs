using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>匹配已有流水和新导入的交易。</summary>
internal static class TradeMatcher
{
    /// <summary>手续费可能在后一次导入时补齐，因此不参与成交匹配。</summary>
    private readonly record struct MatchKey(DateOnly TradeDate, string Action, string Symbol, decimal Quantity, long NetAmountInCents);

    /// <summary>提取导入去重和补填手续费共用的匹配字段。</summary>
    private static MatchKey GetMatchKey(Trade trade) =>
        new(trade.TradeDate, trade.Action, trade.Symbol, trade.Quantity, trade.NetAmountInCents);

    /// <summary>
    /// 按次数匹配。文件中超出已有笔数的相同成交仍需入账。
    /// </summary>
    public static List<Trade> FindNewTrades(IEnumerable<Trade> existing, IEnumerable<Trade> incoming)
    {
        var counts = new Dictionary<MatchKey, int>();
        foreach (var trade in existing)
        {
            var key = GetMatchKey(trade);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        var result = new List<Trade>();
        foreach (var trade in incoming)
        {
            var key = GetMatchKey(trade);
            if (counts.GetValueOrDefault(key) > 0)
            {
                counts[key]--;
            }
            else
            {
                result.Add(trade);
            }
        }

        return result;
    }

    /// <summary>
    /// 按与 FindNewTrades 相同的条件匹配，返回可以补填手续费的已有记录（FeeInCents 已填入新值）。
    /// </summary>
    public static List<Trade> FindFeeUpdates(IEnumerable<Trade> existing, IEnumerable<Trade> incoming)
    {
        var matches = new Dictionary<MatchKey, Queue<Trade>>();
        foreach (var trade in existing)
        {
            var key = GetMatchKey(trade);
            if (!matches.TryGetValue(key, out var queue))
            {
                queue = new Queue<Trade>();
                matches.Add(key, queue);
            }

            queue.Enqueue(trade);
        }

        var result = new List<Trade>();
        foreach (var trade in incoming)
        {
            if (matches.TryGetValue(GetMatchKey(trade), out var queue)
                && queue.TryDequeue(out var old) && old.FeeInCents == null && trade.FeeInCents != null)
            {
                result.Add(old with { FeeInCents = trade.FeeInCents });
            }
        }

        return result;
    }

    /// <summary>
    /// 导入的交易是否可能已经手动记过：日期、代码、数量相同。
    /// </summary>
    /// <param name="rows">账本里的交易。</param>
    /// <param name="incoming">待导入的一笔。</param>
    /// <returns>疑似重复时为 true。</returns>
    public static bool MatchesManual(IReadOnlyList<Trade> rows, Trade incoming) =>
        rows.Any(r => r.TradeDate == incoming.TradeDate && r.Symbol == incoming.Symbol && r.Source == "手记"
                      && Math.Abs(incoming.Quantity) == Math.Abs(r.Quantity));
}
