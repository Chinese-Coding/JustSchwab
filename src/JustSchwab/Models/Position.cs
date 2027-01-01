using System.Text.RegularExpressions;

namespace JustSchwab.Models;

/// <summary>
/// 单个证券或期权合约的持仓状态，由 Book 逐笔累计得出，不直接存数据库。
/// </summary>
internal partial class Position(string code)
{
    public readonly string Symbol = code;

    // 持仓数量，负数表示空头。
    public decimal Quantity;
    // 当前持仓的成本；空头时是开仓收入，记为负数。
    public decimal Basis;
    // 已实现交易盈亏
    public decimal RealizedGain;
    // 这只证券的股息及扣税等净额。
    public decimal Income;

    /// <summary>已实现的交易盈亏和税后分配，清仓后即为总盈亏。</summary>
    public decimal RealizedTotal => RealizedGain + Income;

    // 先按代码格式猜类别；股票/基金之后由 Book 根据备注判断，或由用户手动指定。
    public string Kind = GetOptionCodeRegex().IsMatch(code) ? "期权"
        : GetTreasuryCodeRegex().IsMatch(code) ? "美国国债" : "未分类";

    private const decimal SharesPerContract = 100m;
    private const decimal PerFaceDollar = .01m;

    // 换算成“价格 × 多少”里的乘数：一张期权对应 100 股；国债按每 100 美元面值报价，所以乘 0.01。
    public decimal Units => Quantity * Kind switch
    {
        "期权" => SharesPerContract,
        "美国国债" => PerFaceDollar,
        _ => 1m
    };

    /// <summary>按报价单位计算市值，缺价时保留未知状态。</summary>
    public decimal? CalculateMarketValue(decimal? price) => Units * price;

    // expired：最后一笔持仓变动是否为期权到期。last：最后一次持仓变动的日期。
    public bool IsExpired;
    public DateOnly LastTradeDate;

    /// <summary>匹配嘉信和紧凑格式的期权合约。</summary>
    [GeneratedRegex(@"( \d{1,2}/\d{1,2}/\d{4} [\d.]+ [CP]$|\d{6}[CP]\d{8}$)")]
    private static partial Regex GetOptionCodeRegex();

    /// <summary>匹配美国国债的 CUSIP 代码。</summary>
    [GeneratedRegex("^912[A-Z0-9]{6}$")]
    private static partial Regex GetTreasuryCodeRegex();
}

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
