using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.ViewModels;

/// <summary>
/// 交易流水页把再投资股息和它的预扣税显示成一行。只影响显示，账本里仍是多条记录。
/// </summary>
internal static class DividendMerge
{
    public static bool Tax(string action)
    {
        return Book.DividendTax(action);
    }

    /// <summary>
    /// 每个元素是流水表的一行。合并行里股息排在前面，位置取第一条股息原来的位置。
    /// 同一天同一代码还有其他类型的股息时，分不清税属于哪一笔，保持原样。
    /// </summary>
    public static List<Trade[]> Rows(IReadOnlyList<Trade> trades)
    {
        var groups = trades
            .Where(t => t.Symbol != "" && (Tax(t.Action) || ActivityFilter.Matches("分红", t.Action)))
            .GroupBy(t => (t.Day, t.Symbol))
            .Where(g => g.Any(t => Tax(t.Action))
                        && g.Any(t => !Tax(t.Action))
                        && g.All(t => Tax(t.Action) || t.Action == "Reinvest Dividend"))
            .ToDictionary(g => g.Key, g => g.OrderBy(t => Tax(t.Action)).ToArray());
        var result = new List<Trade[]>();
        foreach (var t in trades)
        {
            if (!groups.TryGetValue((t.Day, t.Symbol), out var group) ||
                !group.Contains(t, ReferenceEqualityComparer.Instance))
            {
                result.Add([t]);
            }
            else if (ReferenceEquals(t, group[0]))
            {
                result.Add(group);
            }
        }

        return result;
    }
}
