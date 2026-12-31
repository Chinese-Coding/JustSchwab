using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>主窗口的证券分类与筛选。</summary>
internal partial class MainWindow
{
    // 当前选中的类别（可多选），空表示全部。
    private readonly HashSet<string> _categories = [];

    /// <summary>切换单个类别，选择全部时清空筛选。</summary>
    private void ToggleCategory(string kind)
    {
        if (kind == "全部")
        {
            _categories.Clear();
        }
        else if (!_categories.Add(kind))
        {
            _categories.Remove(kind);
        }

        GoToFirstPage();
    }

    /// <summary>
    /// 生成类别筛选按钮。持仓页只统计未清仓的，清仓页只统计已清仓的。
    /// </summary>
    private void BuildCategoryChips()
    {
        List<Position> assets = [.. _book.Assets.Values.Where(p => (p.Quantity != 0) == (_page == 0))];
        foreach (var kind in new[] { "全部", "股票", "基金", "美国国债", "期权", "未分类" })
        {
            var count = kind == "全部" ? assets.Count : assets.Count(p => p.Kind == kind);
            var active = kind == "全部" ? _categories.Count == 0 : _categories.Contains(kind);
            if (kind == "未分类" && !active && count == 0)
            {
                continue;
            }

            var chip = CreateButton($"{(active ? "✓ " : "")}{kind}  {count}", () => ToggleCategory(kind));
            chip.Background = active ? Tint : Surface;
            chip.Foreground = active ? Link : Muted;
            chip.CornerRadius = new CornerRadius(18);
            chip.Padding = new Thickness(12, 5);
            chip.FontSize = 13;
            ToolTip.SetTip(chip, kind == "全部" ? "清除类别筛选" : "可多选，再次点击取消");
            _filters.Children.Add(chip);
        }
    }

    /// <summary>
    /// 表格里的证券名称：点击看流水；股票/基金旁边附带修改类别的菜单。
    /// </summary>
    private Control CreateAssetLink(Position p)
    {
        var link = CreateButton(p.Symbol, () => OpenLedger(p.Symbol));
        link.Foreground = Link;
        link.Background = Brushes.Transparent;
        link.FontWeight = FontWeight.SemiBold;
        link.Padding = new Thickness(0, 5);
        ToolTip.SetTip(link, "查看 " + p.Symbol + " 的交易流水");
        if (p.Kind is "美国国债" or "期权")
        {
            return link;
        }

        var kind = CreateButton(p.Kind + " ▾", () =>
        {
        });
        kind.FontSize = 12;
        kind.Foreground = Muted;
        kind.Padding = new Thickness(5, 3);
        ToolTip.SetTip(kind, "修改证券类别");
        var menu = new MenuFlyout();
        foreach (var choice in new[] { "股票", "基金", "自动识别" })
        {
            var item = new MenuItem { Header = choice };
            item.Click += async (_, _) =>
            {
                try
                {
                    _db.SetCategory(p.Symbol, choice);
                    Reload();
                }
                catch (Exception ex)
                {
                    _logger.LogFailure($"无法保存分类：{p.Symbol}", ex);
                    await ShowMessageAsync("无法保存分类", ex.Message);
                }
            };
            menu.Items.Add(item);
        }

        kind.Flyout = menu;
        return CreateRowPanel(link, kind);
    }
}
