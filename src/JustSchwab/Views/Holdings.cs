using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using JustSchwab.Models;

namespace JustSchwab.Views;

internal partial class MainWindow
{
    // 持仓页的一行。Value 市值，Share 占比，Floating 浮动盈亏，Return 浮动收益率，Total 总盈亏；缺报价时为 null。
    private record HoldingRow(Position Position, decimal? Price, decimal? Value, decimal? Share)
    {
        public decimal? Floating => Value - Position.basis;
        // 空头的成本是负数，除以绝对值，使收益率和盈亏同号。
        public decimal? Return => Position.basis == 0 ? null : Floating / Math.Abs(Position.basis);
        public decimal? Total => Floating + Position.real + Position.income;
    }

    private string _sort = "市值";
    private bool _ascending;

    // 计算每个持仓的市值和占比。
    // Shares are measured against all long positions, so category filters and search do not change them.
    // Short positions and positions without a quote have no share.
    private List<HoldingRow> Holdings()
    {
        var priced = _book.assets.Values.Where(p => p.qty != 0).Select(p =>
        {
            decimal? price = _prices.TryGetValue(p.code, out var n) ? n : null;
            return new HoldingRow(p, price, price * p.Units, null);
        }).ToList();
        var total = priced.Sum(h => h.Value > 0 ? h.Value.Value : 0);
        return priced.Select(h => h with { Share = h.Value > 0 ? h.Value / total : null }).ToList();
    }

    // 按当前选中的列排序。
    private IEnumerable<HoldingRow> Sorted(IEnumerable<HoldingRow> holdings)
    {
        if (_sort == "证券 / 合约")
        {
            return _ascending
                ? holdings.OrderBy(h => h.Position.code, StringComparer.Ordinal)
                : holdings.OrderByDescending(h => h.Position.code, StringComparer.Ordinal);
        }

        Func<HoldingRow, decimal?> key = _sort switch
        {
            "成本" => h => h.Position.basis,
            "占比" => h => h.Share,
            "浮动盈亏" => h => h.Floating,
            "收益率" => h => h.Return,
            "已实现" => h => h.Position.real,
            "税后分配" => h => h.Position.income,
            "总盈亏" => h => h.Total,
            _ => h => h.Value
        };
        // Unknown values stay at the bottom in both directions.
        var known = holdings.OrderBy(h => key(h) == null);
        return (_ascending ? known.ThenBy(key) : known.ThenByDescending(key))
            .ThenBy(h => h.Position.code, StringComparer.Ordinal);
    }

    // 可点击排序的表头：再点一次反向。
    private Button SortHeader(string title)
    {
        var active = _sort == title;
        var button = Click(active ? title + (_ascending ? " ↑" : " ↓") : title, () =>
        {
            _ascending = _sort == title ? !_ascending : title == "证券 / 合约";
            _sort = title;
            Render();
        });
        button.Name = "Sort" + title;
        button.FontSize = 13;
        button.Padding = new Thickness(0, 4);
        button.Background = Brushes.Transparent;
        button.Foreground = active ? Ink : Muted;
        button.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
        ToolTip.SetTip(button, title switch
        {
            "占比" => "占有报价多头持仓市值的比例，不含现金。点击排序",
            "收益率" => "浮动盈亏 ÷ 成本（空头为开仓收入），不含已实现盈亏和分配。点击排序",
            _ => "点击排序"
        });
        return button;
    }
}
