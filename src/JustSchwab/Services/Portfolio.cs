using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>
/// 一项持仓的估值结果；缺报价时市值及由它算出的数字为 null。
/// </summary>
/// <param name="Position">持仓。</param>
/// <param name="Price">当前报价。</param>
/// <param name="Value">市值。</param>
/// <param name="Share">占有报价多头持仓市值的比例。</param>
internal record HoldingRow(Position Position, decimal? Price, decimal? Value, decimal? Share)
{
    /// <summary>浮动盈亏。</summary>
    public decimal? Floating => Value - Position.basis;

    /// <summary>浮动收益率。空头的成本是负数，除以绝对值，使收益率和盈亏同号。</summary>
    public decimal? Return => Position.basis == 0 ? null : Floating / Math.Abs(Position.basis);

    /// <summary>浮动盈亏、已实现盈亏和分配之和。</summary>
    public decimal? Total => Floating + Position.real + Position.income;
}

/// <summary>
/// 当前持仓的计算。
/// </summary>
internal static class Portfolio
{
    /// <summary>
    /// 计算每个持仓的市值和占比。占比以全部有报价的多头持仓为分母，因此不受界面筛选影响；
    /// 空头和缺报价的持仓没有占比。
    /// </summary>
    /// <param name="book">账本。</param>
    /// <param name="prices">代码到当前报价。</param>
    /// <returns>每个持仓一行。</returns>
    public static List<HoldingRow> Holdings(Book book, IReadOnlyDictionary<string, decimal> prices)
    {
        var priced = new List<HoldingRow>();
        var longValue = 0m;
        foreach (var position in book.OpenPositions())
        {
            decimal? price = prices.TryGetValue(position.code, out var quote) ? quote : null;
            var value = price * position.Units;
            priced.Add(new HoldingRow(position, price, value, null));
            if (value > 0)
            {
                longValue += value.Value;
            }
        }

        var result = new List<HoldingRow>();
        foreach (var row in priced)
        {
            result.Add(row with { Share = row.Value > 0 ? row.Value / longValue : null });
        }

        return result;
    }
}
