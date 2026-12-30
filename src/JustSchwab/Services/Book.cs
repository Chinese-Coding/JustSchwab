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
        public decimal Gain => Trade.Cash - Cost;
    }

    // 平仓明细
    public List<Closing> closings = [];
    // 出入金，计算账户收益率用
    public List<Trade> transfers = [];
    // 股息、利息、费用等
    public List<Trade> distributions = [];
    // 按代码索引的持仓
    public Dictionary<string, Position> assets = new();
    // 需要人工核对的问题
    public List<string> issues = [];
    // 流水现金, 净入金, 已实现盈亏, 股息及其他
    public decimal cash, net, real, income;

    /// <summary>
    /// 取仍有数量的持仓。
    /// </summary>
    /// <returns>持仓列表。</returns>
    public List<Position> OpenPositions() => [.. assets.Values.Where(p => p.qty != 0)];

    /// <summary>税前股息，包括以再投资形式发放的股息。</summary>
    public static bool Dividend(string action) =>
        action is "Qualified Dividend" or "Cash Dividend" or "Reinvest Dividend" or "Non-Qualified Div";

    /// <summary>
    /// 是否为股息的预扣税或境外税。
    /// </summary>
    /// <param name="a">嘉信操作名。</param>
    /// <returns>是税款时为 true。</returns>
    public static bool DividendTax(string a) =>
        a is "NRA Tax Adj" or "NRA Tax" or "NRA Withholding" or "Foreign Tax Paid";

    /// <summary>判断嘉信操作是否表示期权到期。</summary>
    public static bool Expiry(string a)
    {
        return a is "Expired" or "Expiration" or "Option Expiration" or "Option Expired";
    }

    /// <summary>
    /// 操作对持仓的影响：1 买入开多，-1 卖出开空，2 卖出平多，-2 买入平空，0 不影响持仓。
    /// </summary>
    public static int Side(string a)
    {
        return a switch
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
        foreach (var t in rows.OrderBy(t => t.Day))
        {
            var a = t.Action;
            var v = t.Cash;
            var s = t.Symbol;
            var q = Math.Abs(t.Qty);
            // 所有流水都计入现金，之后再按类型归类。
            cash += v;
            switch (a)
            {
                case "Wire Received" or "Wire Sent" or "MoneyLink Transfer" or "MoneyLink Deposit"
                    or "MoneyLink Withdrawal" or "ACH Deposit" or "ACH Withdrawal":
                    net += v;
                    transfers.Add(t);
                    continue;
                case "Credit Interest" or "Bank Interest" or "Service Fee" or "Margin Interest" or "Promotional Award":
                    distributions.Add(t);
                    income += v;
                    continue;
                case "Journal" when s != "" && q != 0 && v == 0:
                {
                    var k = (t.Day, s);
                    journals[k] = journals.GetValueOrDefault(k) + t.Qty;
                    continue;
                }
            }

            var div = Dividend(a) || DividendTax(a)
                      || a is "Long Term Cap Gain" or "Short Term Cap Gain" or "Bond Interest";
            var side = Side(a);
            var label = $"{t.Day:yyyy-MM-dd} {s} {a}";
            // 不认识的操作只影响现金，并记一条提示。
            if (!div && side == 0 && !Expiry(a))
            {
                issues.Add(label + " 仅计现金");
                continue;
            }

            if (s == "")
            {
                throw new FormatException(label + " 缺少证券代码");
            }

            if (!assets.TryGetValue(s, out var p))
            {
                assets[s] = p = new Position(s);
            }

            // 带开平仓字样的一定是期权。
            if (a.EndsWith(" to Open") || a.EndsWith(" to Close"))
            {
                p.kind = "期权";
            }

            // 根据嘉信备注里的关键词判断基金还是股票；基金关键词优先。
            if (t.Source != "手记" && p.kind is "未分类" or "股票")
            {
                if (FundNoteRegex().IsMatch(t.Note))
                {
                    p.kind = "基金";
                }
                else if (StockNoteRegex().IsMatch(t.Note))
                {
                    p.kind = "股票";
                }
            }

            // 股息类只记收入，不改变持仓。
            if (div)
            {
                distributions.Add(t);
                p.income += v;
                income += v;
                continue;
            }

            p.last = t.Day;
            p.expired = Expiry(a);
            // 到期流水没有方向，按当前持仓推断；没写数量时视为全部到期。
            if (p.expired)
            {
                if (p.kind != "期权")
                {
                    throw new FormatException(label + " 无法识别期权");
                }

                side = 2 * Math.Sign(p.qty);
                if (q == 0)
                {
                    q = Math.Abs(p.qty);
                }
            }

            if (q == 0 || side == 0)
            {
                throw new FormatException(label + " 数量无效");
            }

            // 开仓：数量增加（空头为负），成本减去净额（买入净额为负，所以成本增加）。
            // 已有反向持仓或净额正负不对时报错。
            if (Math.Abs(side) == 1)
            {
                if (p.qty * side < 0 || v * side > 0)
                {
                    throw new FormatException(label + " 开仓方向异常");
                }

                p.qty += q * side;
                p.basis -= v;
            }
            else
            {
                if (p.qty * Math.Sign(side) < q || v * side < 0)
                {
                    throw new FormatException(label + " 平仓异常，请检查缺失或重复的交易");
                }

                // 平仓：按平均成本分摊；全部平掉时直接取剩余成本，避免除法留下尾差。
                var cost = q == Math.Abs(p.qty) ? p.basis : p.basis * q / Math.Abs(p.qty);
                closings.Add(new Closing(t, q, cost));
                p.real += v - cost;
                real += v - cost;
                p.basis -= cost;
                p.qty -= Math.Sign(side) * q;
            }
        }

        foreach (var j in journals.Where(j => j.Value != 0))
        {
            issues.Add(j.Key + " 转账数量未抵消");
        }

        // 过了到期日却还有持仓的期权，提示用户核对。
        foreach (var p in assets.Values.Where(p => p.qty != 0 && p.kind == "期权"))
        {
            var parts = p.code.Split(' ');
            if (parts.Length >= 2 && DateOnly.TryParseExact(parts[1], "M/d/yyyy", out var exp) &&
                exp < (asOf ?? Market.Today()))
            {
                issues.Add(p.code + " 到期待核对");
            }
        }
    }

    /// <summary>根据证券描述识别基金。</summary>
    [GeneratedRegex(@"\b(ETF|FUND|FUNDS|EXCHANGE TRADED FUND)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FundNoteRegex();

    /// <summary>根据发行人描述识别股票。</summary>
    [GeneratedRegex(@"\b(CORP|CLASS [A-Z]|INC|PBC|COMMON STOCK|PLC|LTD)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StockNoteRegex();
}
