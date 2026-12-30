using System.Text.RegularExpressions;
using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>
/// 核算核心：把全部流水按日期顺序过一遍，算出持仓、成本、已实现盈亏和收入。
/// 结果不落库，账本一变就重新计算。构造函数也被用作校验：流水自相矛盾时抛 FormatException。
/// </summary>
internal partial class Book
{
    /// <summary>
    /// 一次平仓：对应的交易、平掉的数量和分摊到的成本。
    /// </summary>
    public record Closing(Trade Trade, decimal Quantity, decimal Cost)
    {
        public decimal Gain => Trade.NetAmountInDollars - Cost;
    }

    // 平仓明细
    public List<Closing> Closings = [];
    // 出入金，计算账户收益率用
    public List<Trade> Transfers = [];
    // 股息、利息、费用等
    public List<Trade> Distributions = [];
    // 按代码索引的持仓
    public Dictionary<string, Position> Assets = new();
    // 需要人工核对的问题
    public List<string> Issues = [];
    // 流水现金, 净入金, 已实现盈亏, 股息及其他
    public decimal Cash, NetDeposits, RealizedGain, Income;

    /// <summary>
    /// 取仍有数量的持仓。
    /// </summary>
    /// <returns>持仓列表。</returns>
    public List<Position> GetOpenPositions() => [.. Assets.Values.Where(position => position.Quantity != 0)];

    /// <summary>税前股息，包括以再投资形式发放的股息。</summary>
    public static bool IsDividend(string action) =>
        action is "Qualified Dividend" or "Cash Dividend" or "Reinvest Dividend" or "Non-Qualified Div";

    /// <summary>
    /// 是否为股息的预扣税或境外税。
    /// </summary>
    /// <param name="action">嘉信操作名。</param>
    /// <returns>是税款时为 true。</returns>
    public static bool IsDividendTax(string action) =>
        action is "NRA Tax Adj" or "NRA Tax" or "NRA Withholding" or "Foreign Tax Paid";

    /// <summary>判断嘉信操作是否表示期权到期。</summary>
    public static bool IsOptionExpiration(string action)
    {
        return action is "Expired" or "Expiration" or "Option Expiration" or "Option Expired";
    }

    /// <summary>
    /// 操作对持仓的影响：1 买入开多，-1 卖出开空，2 卖出平多，-2 买入平空，0 不影响持仓。
    /// </summary>
    public static int GetPositionEffect(string action)
    {
        return action switch
        {
            "Buy" or "Reinvest Shares" or "Buy to Open" => 1,
            "Sell Short" or "Sell to Open" => -1,
            "Sell" or "Sell to Close" or "Redemption" or "Matured" => 2,
            "Buy to Cover" or "Buy to Close" => -2,
            _ => 0
        };
    }

    /// <summary>
    /// asOf 是账本截止日，判断期权是否过期时用它；默认是今天。
    /// </summary>
    public Book(IEnumerable<Trade> rows, DateOnly? asOf = null)
    {
        // 内部转账成对出现，按（日期, 代码）累加数量，正常情况下应抵消为 0。
        var journals = new Dictionary<(DateOnly, string), decimal>();
        foreach (var trade in rows.OrderBy(trade => trade.TradeDate))
        {
            var action = trade.Action;
            var netAmount = trade.NetAmountInDollars;
            var symbol = trade.Symbol;
            var quantity = Math.Abs(trade.Quantity);
            // 所有流水都计入现金，之后再按类型归类。
            Cash += netAmount;
            switch (action)
            {
                case "Wire Received" or "Wire Sent" or "MoneyLink Transfer" or "MoneyLink Deposit"
                    or "MoneyLink Withdrawal" or "ACH Deposit" or "ACH Withdrawal":
                    NetDeposits += netAmount;
                    Transfers.Add(trade);
                    continue;
                case "Credit Interest" or "Bank Interest" or "Service Fee" or "Margin Interest" or "Promotional Award":
                    Distributions.Add(trade);
                    Income += netAmount;
                    continue;
                case "Journal" when symbol != "" && quantity != 0 && netAmount == 0:
                {
                    var journalKey = (trade.TradeDate, symbol);
                    journals[journalKey] = journals.GetValueOrDefault(journalKey) + trade.Quantity;
                    continue;
                }
            }

            var isDistribution = IsDividend(action) || IsDividendTax(action)
                      || action is "Long Term Cap Gain" or "Short Term Cap Gain" or "Bond Interest";
            var side = GetPositionEffect(action);
            var label = $"{trade.TradeDate:yyyy-MM-dd} {symbol} {action}";
            // 不认识的操作只影响现金，并记一条提示。
            if (!isDistribution && side == 0 && !IsOptionExpiration(action))
            {
                Issues.Add(label + " 仅计现金");
                continue;
            }

            if (symbol == "")
            {
                throw new FormatException(label + " 缺少证券代码");
            }

            if (!Assets.TryGetValue(symbol, out var position))
            {
                Assets[symbol] = position = new Position(symbol);
            }

            // 带开平仓字样的一定是期权。
            if (action.EndsWith(" to Open") || action.EndsWith(" to Close"))
            {
                position.Kind = "期权";
            }

            // 根据嘉信备注里的关键词判断基金还是股票；基金关键词优先。
            if (trade.Source != "手记" && position.Kind is "未分类" or "股票")
            {
                if (GetFundNoteRegex().IsMatch(trade.Note))
                {
                    position.Kind = "基金";
                }
                else if (GetStockNoteRegex().IsMatch(trade.Note))
                {
                    position.Kind = "股票";
                }
            }

            // 股息类只记收入，不改变持仓。
            if (isDistribution)
            {
                Distributions.Add(trade);
                position.Income += netAmount;
                Income += netAmount;
                continue;
            }

            position.LastTradeDate = trade.TradeDate;
            position.IsExpired = IsOptionExpiration(action);
            // 到期流水没有方向，按当前持仓推断；没写数量时视为全部到期。
            if (position.IsExpired)
            {
                if (position.Kind != "期权")
                {
                    throw new FormatException(label + " 无法识别期权");
                }

                side = 2 * Math.Sign(position.Quantity);
                if (quantity == 0)
                {
                    quantity = Math.Abs(position.Quantity);
                }
            }

            if (quantity == 0 || side == 0)
            {
                throw new FormatException(label + " 数量无效");
            }

            // 开仓：数量增加（空头为负），成本减去净额（买入净额为负，所以成本增加）。
            // 已有反向持仓或净额正负不对时报错。
            if (Math.Abs(side) == 1)
            {
                if (position.Quantity * side < 0 || netAmount * side > 0)
                {
                    throw new FormatException(label + " 开仓方向异常");
                }

                position.Quantity += quantity * side;
                position.Basis -= netAmount;
            }
            else
            {
                if (position.Quantity * Math.Sign(side) < quantity || netAmount * side < 0)
                {
                    throw new FormatException(label + " 平仓异常，请检查缺失或重复的交易");
                }

                // 平仓：按平均成本分摊；全部平掉时直接取剩余成本，避免除法留下尾差。
                var cost = quantity == Math.Abs(position.Quantity) ? position.Basis : position.Basis * quantity / Math.Abs(position.Quantity);
                Closings.Add(new Closing(trade, quantity, cost));
                position.RealizedGain += netAmount - cost;
                RealizedGain += netAmount - cost;
                position.Basis -= cost;
                position.Quantity -= Math.Sign(side) * quantity;
            }
        }

        foreach (var j in journals.Where(j => j.Value != 0))
        {
            Issues.Add(j.Key + " 转账数量未抵消");
        }

        // 过了到期日却还有持仓的期权，提示用户核对。
        foreach (var position in Assets.Values.Where(position => position.Quantity != 0 && position.Kind == "期权"))
        {
            var parts = position.Symbol.Split(' ');
            if (parts.Length >= 2 && DateOnly.TryParseExact(parts[1], "M/d/yyyy", out var exp) &&
                exp < (asOf ?? Market.GetCurrentMarketDate()))
            {
                Issues.Add(position.Symbol + " 到期待核对");
            }
        }
    }

    /// <summary>根据证券描述识别基金。</summary>
    [GeneratedRegex(@"\b(ETF|FUND|FUNDS|EXCHANGE TRADED FUND)\b", RegexOptions.IgnoreCase)]
    private static partial Regex GetFundNoteRegex();

    /// <summary>根据发行人描述识别股票。</summary>
    [GeneratedRegex(@"\b(CORP|CLASS [A-Z]|INC|PBC|COMMON STOCK|PLC|LTD)\b", RegexOptions.IgnoreCase)]
    private static partial Regex GetStockNoteRegex();
}
