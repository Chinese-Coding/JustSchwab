using JustSchwab.Services;

namespace JustSchwab.Models;

/// <summary>
/// 某个月末的账本。
/// </summary>
/// <param name="End">月末日期。</param>
/// <param name="Book">累计到这个月末的账本。</param>
/// <param name="IsCurrent">这个月是否还没过完；是则估值用当前报价。</param>
internal record MonthBook(DateOnly End, Book Book, bool IsCurrent)
{
    /// <summary>月末仍有数量的持仓。</summary>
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
/// <param name="Opening">期初账本。</param>
/// <param name="OpeningValue">期初估值。</param>
/// <param name="Trades">期间全部流水。</param>
/// <param name="Rate">期间收益率，不年化；无法计算时为 null。</param>
internal record MonthlyReportRow(
    MonthBook Month,
    bool IsYear,
    decimal NetDeposit,
    decimal Realized,
    decimal Income,
    decimal Cash,
    decimal? Fees,
    decimal? Value,
    MonthBook Opening,
    decimal? OpeningValue,
    IReadOnlyList<Trade> Trades,
    double? Rate
)
{
    /// <summary>扣除净入金后的账户价值变动。</summary>
    public decimal? TotalProfit => Value - OpeningValue - NetDeposit;

    /// <summary>当期已实现交易盈亏和税后分配之和。</summary>
    public decimal RealizedTotal => Realized + Income;

    /// <summary>扣除已实现部分，跨月平仓时抵消期初已有的浮盈浮亏。</summary>
    public decimal? UnrealizedChange => TotalProfit - RealizedTotal;
}

/// <summary>资产占比图里的一块。Share 以图中全部正值之和为分母。</summary>
internal record AllocationSlice(string Name, decimal Value, decimal Share);

/// <summary>按收入类型或证券汇总的金额及对应明细。</summary>
internal record BreakdownGroup<T>(string Key, decimal Total, List<T> Items);

/// <summary>证券在期初和期末的持仓。未持有时浮盈为零，持有但缺价时未知。</summary>
internal record HoldingChange(string Symbol, HoldingRow? Opening, HoldingRow? Closing)
{
    public decimal? Change => (Closing == null ? 0m : Closing.Floating) - (Opening == null ? 0m : Opening.Floating);
}

/// <summary>当期分类流水和持仓变动。</summary>
internal record PeriodDetails(
    IEnumerable<Trade> Transfers,
    IEnumerable<TradeClosing> Closings,
    IEnumerable<Trade> Distributions,
    IEnumerable<Trade> Fees,
    List<HoldingChange> Holdings
);
