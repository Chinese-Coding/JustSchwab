using System.Text.RegularExpressions;
using JustSchwab.Models;

namespace JustSchwab.Services;

internal partial class Book
{
    public record Closing(Trade Trade, decimal Quantity, decimal Cost)
    {
        public decimal Gain => Trade.Cash - Cost;
    }

    public List<Closing> closings = [];
    public List<Trade> distributions = [];
    public Dictionary<string, Position> assets = new();
    public List<string> issues = [];
    public decimal cash, net, real, income;

    public static bool Expiry(string a)
    {
        return a is "Expired" or "Expiration" or "Option Expiration" or "Option Expired";
    }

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

    public Book(IEnumerable<Trade> rows)
    {
        var journals = new Dictionary<(DateOnly, string), decimal>();
        foreach (var t in rows.OrderBy(t => t.Day))
        {
            var a = t.Action;
            var v = t.Cash;
            var s = t.Symbol;
            var q = Math.Abs(t.Qty);
            cash += v;
            switch (a)
            {
                case "Wire Received" or "Wire Sent" or "MoneyLink Transfer" or "MoneyLink Deposit"
                    or "MoneyLink Withdrawal" or "ACH Deposit" or "ACH Withdrawal":
                    net += v;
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

            var div = a is "Qualified Dividend" or "Cash Dividend" or "Reinvest Dividend" or "Non-Qualified Div"
                or "NRA Tax Adj" or "NRA Tax" or "NRA Withholding" or "Foreign Tax Paid" or "Long Term Cap Gain"
                or "Short Term Cap Gain" or "Bond Interest";
            var side = Side(a);
            var label = $"{t.Day:yyyy-MM-dd} {s} {a}";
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

            if (a.EndsWith(" to Open") || a.EndsWith(" to Close"))
            {
                p.kind = "期权";
            }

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

            if (div)
            {
                distributions.Add(t);
                p.income += v;
                income += v;
                continue;
            }

            p.last = t.Day;
            p.expired = Expiry(a);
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

        foreach (var p in assets.Values.Where(p => p.qty != 0 && p.kind == "期权"))
        {
            var parts = p.code.Split(' ');
            if (parts.Length >= 2 && DateOnly.TryParseExact(parts[1], "M/d/yyyy", out var exp) &&
                exp < DateOnly.FromDateTime(DateTime.Today))
            {
                issues.Add(p.code + " 到期待核对");
            }
        }
    }

    [GeneratedRegex(@"\b(ETF|FUND|FUNDS|EXCHANGE TRADED FUND)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FundNoteRegex();

    [GeneratedRegex(@"\b(CORP|CLASS [A-Z]|INC|PBC|COMMON STOCK|PLC|LTD)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StockNoteRegex();
}
