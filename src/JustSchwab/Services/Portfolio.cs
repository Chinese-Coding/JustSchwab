using JustSchwab.Models;

namespace JustSchwab.Services;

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
    public static List<HoldingRow> GetHoldings(Book book, IReadOnlyDictionary<string, decimal> prices) =>
        GetHoldings(book, Valuation.CreatePriceLookup(prices));

    /// <summary>按指定时点的取价函数计算持仓。</summary>
    public static List<HoldingRow> GetHoldings(Book book, Func<string, decimal?> priceFor)
    {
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
