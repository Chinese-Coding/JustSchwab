using Avalonia;
using Avalonia.Controls;
using JustSchwab.Models;

namespace JustSchwab.Views;

internal partial class MainWindow
{
    private const int PageSize = 25;
    private int _ledgerPage;
    private readonly ComboBox _month = new() { Width = 132, CornerRadius = new CornerRadius(8) };
    private readonly StackPanel _pager = Line();

    /// <summary>
    /// 筛选条件变化后回到第一页并重画。
    /// </summary>
    private void FirstPage()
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
        var choices = _rows.Select(t => t.Day.ToString("yyyy-MM")).Distinct().Reverse().Prepend("全部月份").ToList();
        _month.SelectionChanged -= ChangeMonth;
        _month.ItemsSource = choices;
        _month.SelectedIndex = Math.Max(0, choices.IndexOf(selected ?? ""));
        _month.SelectionChanged += ChangeMonth;
    }

    private void ChangeMonth(object? sender, SelectionChangedEventArgs args)
    {
        FirstPage();
    }

    private void Turn(int index)
    {
        _ledgerPage = index;
        _scroll.Offset = default;
        Render();
    }

    /// <summary>
    /// 生成翻页按钮，返回当前页的行。
    /// </summary>
    private IEnumerable<Trade[]> PageRows(List<Trade[]> filtered)
    {
        var pages = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
        _ledgerPage = Math.Clamp(_ledgerPage, 0, pages - 1);
        _pager.Children.Clear();
        Nav("首页", 0);
        Nav("上一页", _ledgerPage - 1);
        _pager.Children.Add(Label($"第 {_ledgerPage + 1} / {pages} 页    ·    每页 {PageSize} 行", 13));
        Nav("下一页", _ledgerPage + 1);
        Nav("末页", pages - 1);
        return filtered.Skip(_ledgerPage * PageSize).Take(PageSize);

        void Nav(string title, int target)
        {
            var button = Click(title, () => Turn(target));
            button.FontSize = 13;
            button.Padding = new Thickness(12, 5);
            button.IsEnabled = target >= 0 && target < pages && target != _ledgerPage;
            _pager.Children.Add(button);
        }
    }
}
