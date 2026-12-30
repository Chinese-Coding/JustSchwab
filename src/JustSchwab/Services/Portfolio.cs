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
    /// <summary>每报价单位的持仓成本。</summary>
    public decimal AveragePrice => Position.Basis / Position.Units;

    /// <summary>扣除该证券已实现交易盈亏后的回本价。</summary>
    public decimal BreakEvenPrice => (Position.Basis - Position.RealizedGain) / Position.Units;

    /// <summary>浮动盈亏。</summary>
    public decimal? Floating => Value - Position.Basis;

    /// <summary>浮动收益率。空头的成本是负数，除以绝对值，使收益率和盈亏同号。</summary>
    public decimal? Return => Position.Basis == 0 ? null : Floating / Math.Abs(Position.Basis);

    /// <summary>浮动盈亏、已实现盈亏和分配之和。</summary>
    public decimal? Total => Floating + Position.RealizedTotal;
}

/// <summary>账户概览。缺报价时估值、累计盈亏和年化收益率均为空。</summary>
internal record AccountSummary(decimal? Value, decimal? Profit, double? Annualized, int Missing);

/// <summary>
/// 当前账户与持仓的计算。
/// </summary>
internal static class Portfolio
{
    /// <summary>汇总当前账户，累计盈亏扣除净入金。</summary>
    public static AccountSummary BuildSummary(Book book, IReadOnlyDictionary<string, decimal> prices, DateOnly today)
    {
        var missing = book.GetOpenPositions().Count(p => !prices.ContainsKey(p.Symbol));
        var total = Valuation.CalculateAccountValue(book, Valuation.CreatePriceLookup(prices));
        var rate = total is { } value ? Returns.CalculateAnnualizedReturn(book.Transfers, value, today) : null;
        return new AccountSummary(total, total - book.NetDeposits, rate, missing);
    }

    /// <summary>按剩余成本绝对值和最近交易日倒序列出清仓证券，同值保留账本顺序。</summary>
    public static IEnumerable<Position> GetClosedPositions(Book book)
    {
        var closed = book.Assets.Values.Where(position => position.Quantity == 0).ToList();

        var byCost = closed.OrderByDescending(p => Math.Abs(p.Basis));
        return byCost.ThenByDescending(p => p.LastTradeDate);
    }

    /// <summary>
    /// 计算每个持仓的市值和占比。占比以全部有报价的多头持仓为分母，因此不受界面筛选影响；
    /// 空头和缺报价的持仓没有占比。
    /// </summary>
    /// <param name="book">账本。</param>
    /// <param name="prices">代码到当前报价。</param>
    /// <returns>每个持仓一行。</returns>
    public static List<HoldingRow> GetHoldings(Book book, IReadOnlyDictionary<string, decimal> prices)
    {
        var priceFor = Valuation.CreatePriceLookup(prices);
        var priced = new List<HoldingRow>();
        var longValue = 0m;
        foreach (var position in book.GetOpenPositions())
        {
            var price = priceFor(position.Symbol);
            var value = position.CalculateMarketValue(price);
            priced.Add(new HoldingRow(position, price, value, null));
            if (value > 0)
            {
                longValue += value.Value;
            }
        }

        return [.. priced.Select(row => row with { Share = row.Value > 0 ? row.Value / longValue : null })];
    }
}
