using Avalonia;
using Avalonia.Controls;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>流水的月份筛选和分页导航。</summary>
internal partial class MainWindow
{
    // 限制一次创建的表格控件数，避免大账本切页时卡顿。
    private const int PageSize = 25;
    private int _ledgerPage;
    private readonly ComboBox _month = new() { Width = 132, CornerRadius = new CornerRadius(8) };
    private readonly StackPanel _pager = CreateRowPanel();

    /// <summary>
    /// 筛选条件变化后回到第一页并重画。
    /// </summary>
    private void GoToFirstPage()
    {
        if (_navigating)
        {
            return;
        }

        _ledgerPage = 0;
        _scroll.Offset = default;
        Render();
    }

    /// <summary>
    /// 根据现有交易刷新月份下拉框，尽量保留原来的选择。
    /// </summary>
    private void PopulateMonths()
    {
        var selected = _month.SelectedItem as string;
        var choices = new List<string> { "全部月份" };
        // 流水按日期升序存放，逆序遍历时同月交易相邻。
        for (var i = _rows.Count - 1; i >= 0; i--)
        {
            var month = _rows[i].TradeDate.ToString("yyyy-MM");
            if (choices[^1] != month)
            {
                choices.Add(month);
            }
        }

        _month.SelectionChanged -= ChangeMonth;
        _month.ItemsSource = choices;
        _month.SelectedIndex = Math.Max(0, choices.IndexOf(selected ?? ""));
        _month.SelectionChanged += ChangeMonth;
    }

    /// <summary>切换月份后从第一页显示。</summary>
    private void ChangeMonth(object? sender, SelectionChangedEventArgs args)
    {
        GoToFirstPage();
    }

    /// <summary>切换到指定页并回到表格顶部。</summary>
    private void GoToPage(int index)
    {
        _ledgerPage = index;
        _scroll.Offset = default;
        Render();
    }

    /// <summary>
    /// 生成翻页按钮，返回当前页的行。
    /// </summary>
    private IEnumerable<LedgerLine> GetPageRows(List<LedgerLine> filtered)
    {
        var pages = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
        _ledgerPage = Math.Clamp(_ledgerPage, 0, pages - 1);
        _pager.Children.Clear();
        Nav("首页", 0);
        Nav("上一页", _ledgerPage - 1);
        _pager.Children.Add(CreateLabel($"第 {_ledgerPage + 1} / {pages} 页    ·    每页 {PageSize} 行", 13));
        Nav("下一页", _ledgerPage + 1);
        Nav("末页", pages - 1);
        var start = _ledgerPage * PageSize;
        var count = Math.Min(PageSize, filtered.Count - start);
        return filtered.GetRange(start, count);

        void Nav(string title, int target)
        {
            var button = CreateButton(title, () => GoToPage(target));
            button.FontSize = 13;
            button.Padding = new Thickness(12, 5);
            button.IsEnabled = target >= 0 && target < pages && target != _ledgerPage;
            _pager.Children.Add(button);
        }
    }
}
