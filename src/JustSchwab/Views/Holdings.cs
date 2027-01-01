using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>持仓表头和排序。</summary>
internal partial class MainWindow
{
    private string _sort = "市值";
    private bool _ascending;

    /// <summary>
    /// 按当前选中的列排序。
    /// </summary>
    private IEnumerable<HoldingRow> SortHoldings(IEnumerable<HoldingRow> holdings)
    {
        if (_sort == "证券 / 合约")
        {
            return _ascending
                ? holdings.OrderBy(h => h.Position.Symbol, StringComparer.Ordinal)
                : holdings.OrderByDescending(h => h.Position.Symbol, StringComparer.Ordinal);
        }

        Func<HoldingRow, decimal?> key = _sort switch
        {
            "成本" => h => h.Position.Basis,
            "占比" => h => h.Share,
            "浮动盈亏" => h => h.Floating,
            "收益率" => h => h.Return,
            "已实现" => h => h.Position.RealizedGain,
            "税后分配" => h => h.Position.Income,
            "总盈亏" => h => h.Total,
            _ => h => h.Value
        };
        // 无论升降序，缺报价的行都排最后，同值按证券代码排序。
        var rows = new List<HoldingRow>(holdings);
        rows.Sort((left, right) =>
        {
            var a = key(left);
            var b = key(right);
            if (a.HasValue != b.HasValue)
            {
                return a.HasValue ? -1 : 1;
            }

            var order = _ascending ? Nullable.Compare(a, b) : Nullable.Compare(b, a);
            return order != 0 ? order : string.CompareOrdinal(left.Position.Symbol, right.Position.Symbol);
        });
        return rows;
    }

    /// <summary>
    /// 可点击排序的表头：再点一次反向。
    /// </summary>
    private Button CreateSortHeader(string title)
    {
        var active = _sort == title;
        var button = CreateButton(active ? title + (_ascending ? " ↑" : " ↓") : title, () =>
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
