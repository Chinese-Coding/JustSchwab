using JustSchwab.Models;
using JustSchwab.Utilities;

namespace JustSchwab.Services;

/// <summary>
/// 计算交易流水页的数字。
/// </summary>
internal static class LedgerReport
{
    /// <summary>
    /// 一行的手续费。合并行同时把预扣税计入，支出记为正数。
    /// </summary>
    /// <param name="line">一行里的交易。</param>
    /// <returns>手续费（美元）。</returns>
    private static decimal CalculateFee(IReadOnlyList<Trade> line)
    {
        var fee = 0m;
        foreach (var trade in line)
        {
            fee += MoneyConverter.ConvertCentsToDollars(trade.FeeInCents ?? 0);
            if (line.Count > 1 && TradeActions.IsDividendTax(trade.Action))
            {
                fee -= trade.NetAmountInDollars;
            }
        }

        return fee;
    }

    /// <summary>
    /// 筛选并合计。合并行里任意一条符合条件就整行保留，避免只显示税前金额。
    /// </summary>
    /// <param name="lines">全部行。</param>
    /// <param name="matches">单笔交易是否符合筛选条件。</param>
    /// <returns>筛选结果和合计。</returns>
    public static LedgerSummary Filter(IReadOnlyList<Trade[]> lines, Func<Trade, bool> matches)
    {
        var filtered = new List<LedgerLine>();
        var count = 0;
        var cash = 0m;
        var fees = 0m;
        var unknownFees = 0;
        foreach (var line in lines)
        {
            if (!line.Any(matches))
            {
                continue;
            }

            var row = new LedgerLine(line, line.Sum(t => t.NetAmountInDollars), CalculateFee(line));
            filtered.Add(row);
            cash += row.Cash;
            fees += row.Fee;
            foreach (var trade in line)
            {
                count++;
                // 只有买卖应当带手续费，股息、出入金等没有记录是正常的。
                if (TradeActions.GetPositionEffect(trade.Action) != 0 && trade.FeeInCents == null)
                {
                    unknownFees++;
                }
            }
        }

        return new LedgerSummary(filtered, count, cash, fees, unknownFees);
    }
}
