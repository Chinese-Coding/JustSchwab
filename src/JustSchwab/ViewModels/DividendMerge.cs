using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.ViewModels;

/// <summary>
/// 交易流水页把再投资股息和它的预扣税显示成一行。只影响显示，账本里仍是多条记录。
/// </summary>
internal static class DividendMerge
{
    /// <summary>同日同证券的候选交易。其他股息会让税款归属不明确。</summary>
    private sealed class Group
    {
        public readonly List<Trade> Dividends = [];
        public readonly List<Trade> Taxes = [];
        public bool Ambiguous;
        public bool CanMerge => !Ambiguous && Taxes.Count > 0 && Dividends.Count > 0;
    }

    /// <summary>
    /// 每个元素是流水表的一行。合并行里股息排在前面，位置取第一条股息原来的位置。
    /// 同一天同一代码还有其他类型的股息时，分不清税属于哪一笔，保持原样。
    /// </summary>
    public static List<Trade[]> BuildRows(IReadOnlyList<Trade> trades)
    {
        var groups = new Dictionary<(DateOnly, string), Group>();
        foreach (var trade in trades)
        {
            var tax = TradeActions.IsDividendTax(trade.Action);
            if (trade.Symbol == "" || (!tax && !TradeActions.IsDividend(trade.Action)))
            {
                continue;
            }

            var key = (trade.TradeDate, trade.Symbol);
            if (!groups.TryGetValue(key, out var group))
            {
                group = new Group();
                groups.Add(key, group);
            }

            if (tax)
            {
                group.Taxes.Add(trade);
            }
            else if (trade.Action == "Reinvest Dividend")
            {
                group.Dividends.Add(trade);
            }
            else
            {
                group.Ambiguous = true;
            }
        }

        var result = new List<Trade[]>();
        foreach (var trade in trades)
        {
            if (!groups.TryGetValue((trade.TradeDate, trade.Symbol), out var group)
                || !group.CanMerge || (!TradeActions.IsDividendTax(trade.Action) && !TradeActions.IsDividend(trade.Action)))
            {
                result.Add([trade]);
            }
            else if (ReferenceEquals(trade, group.Dividends[0]))
            {
                result.Add([.. group.Dividends, .. group.Taxes]);
            }
        }

        return result;
    }
}
