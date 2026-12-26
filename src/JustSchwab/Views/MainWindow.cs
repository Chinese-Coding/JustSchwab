using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.ViewModels;

namespace JustSchwab.Views;

internal partial class MainWindow : Window
{
    private readonly Store _db;
    private List<Trade> _rows = [];
    private Book _book = new([]);
    private Dictionary<string, decimal> _prices = new();
    private readonly StackPanel _content = new(), _tabs = Line(), _filters = Line();
    private readonly UniformGrid _summary = new() { Rows = 1, Columns = 6 };
    private readonly TextBlock _countLabel = Label("", 13);
    private readonly StackPanel _tools = Line();
    private static readonly string[] Names = ["当前持仓", "清仓与到期", "交易流水", "月度汇总"];

    private record Origin(int Page, string? Search, string[] Categories, Vector Offset);

    private Origin? _origin;
    private readonly Button _back;
    private bool _navigating;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _search = new() { Watermark = "代码、操作或备注", Width = 200 };

    private readonly ComboBox _group = new()
    {
        ItemsSource = new[] { "全部类别", "股票", "基金", "未分类", "美国国债", "期权", "资金及其他" },
        SelectedIndex = 0
    };

    private readonly ComboBox _activity = new()
    {
        ItemsSource = new[]
        {
            "全部交易类型", "分红", "分红及扣税", "股息扣税", "再投资买入", "买入", "卖出", "期权交易", "到期与兑付", "出入金", "利息", "费用", "转账", "资本利得分配",
            "其他"
        },
        SelectedIndex = 0,
        Width = 146,
        CornerRadius = new CornerRadius(8)
    };

    private readonly TextBlock _status = Label("");
    private int _page;
    private string? _exact;

    private static StackPanel Line(params Control[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var x in items)
        {
            panel.Children.Add(x);
        }

        return panel;
    }

    private static TextBlock Label(string text, double size = 14)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private Button Btn(string title, Func<Task> action, bool primary = false)
    {
        var b = new Button
        {
            Content = title,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(13, 8),
            Foreground = primary ? Brushes.White : Ink,
            Background = primary ? Accent : Surface,
            Cursor = new Cursor(StandardCursorType.Hand),
            BorderThickness = new Thickness(0)
        };
        b.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception e)
            {
                await Message("操作未完成", e.Message);
            }
        };
        return b;
    }

    private Button Click(string title, Action f, bool primary = false)
    {
        return Btn(title, () =>
        {
            f();
            return Task.CompletedTask;
        }, primary);
    }

    private static void Dock(DockPanel p, Control c, Dock side)
    {
        DockPanel.SetDock(c, side);
        p.Children.Add(c);
    }

    public MainWindow(Store store, bool? updateOnStartup = null)
    {
        _db = store;
        _content.Name = "LedgerTable";
        _countLabel.Name = "ResultCount";
        _month.Name = "MonthFilter";
        _activity.Name = "ActivityFilter";
        _pager.Name = "Pager";
        _scroll.Name = "TableScroll";

        Width = 1290;
        Height = 825;
        MinWidth = 950;
        MinHeight = 580;
        Title = "JustSchwab   ·   嘉信投资账本";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://JustSchwab/Assets/justschwab-icon.png")));
        Background = Canvas;
        Palette(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        ActualThemeVariantChanged += (_, _) => Palette(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        var root = new DockPanel { Margin = new Thickness(26, 22, 26, 14) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 22) };
        Dock(header,
            Line(ThemePicker(), Btn("持仓报价", () => Import(true)), Btn("导入交易", () => Import(false)),
                Btn("＋ 记一笔", Manual, true)), Avalonia.Controls.Dock.Right);
        var brand = Label("JustSchwab", 23);
        brand.FontWeight = FontWeight.Bold;
        var currency = Label("个人账户   /   USD", 13);
        currency.Foreground = Muted;
        header.Children.Add(Line(Mark(), brand, currency));
        Dock(root, header, Avalonia.Controls.Dock.Top);
        Dock(root, _summary, Avalonia.Controls.Dock.Top);
        var toolbar = new DockPanel { Margin = new Thickness(0, 20, 0, 14) };
        _search.CornerRadius = _group.CornerRadius = new CornerRadius(8);
        _tools.Children.Add(_activity);
        _tools.Children.Add(_group);
        _tools.Children.Add(_search);
        Dock(toolbar, _tools, Avalonia.Controls.Dock.Right);
        _tabs.Spacing = 4;
        toolbar.Children.Add(_tabs);
        Dock(root, toolbar, Avalonia.Controls.Dock.Top);
        _countLabel.Foreground = Muted;
        _filters.Margin = new Thickness(0, 0, 0, 12);
        var filterBar = new DockPanel();
        _back = Click("返回", ReturnToOrigin);
        _back.Name = "BackButton";
        _back.Margin = new Thickness(0, 0, 12, 12);
        _back.Foreground = Green;
        ToolTip.SetTip(_back, "返回上一级  Alt + ←");
        Dock(filterBar, _back, Avalonia.Controls.Dock.Left);
        KeyDown += (_, e) =>
        {
            if (_origin == null || e.Key != Key.Left || e.KeyModifiers != KeyModifiers.Alt)
            {
                return;
            }

            e.Handled = true;
            ReturnToOrigin();
        };
        Dock(filterBar, _month, Avalonia.Controls.Dock.Right);
        _month.Margin = new Thickness(0, 0, 0, 12);
        filterBar.Children.Add(_filters);
        Dock(root, filterBar, Avalonia.Controls.Dock.Top);
        _status.Margin = new Thickness(2, 12, 0, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Foreground = Muted;
        _status.FontSize = 13;
        _refresh = Btn("刷新报价", UpdateQuotes);
        SetupQuotes(root, updateOnStartup ?? !File.Exists(Offline));
        Dock(root, _status, Avalonia.Controls.Dock.Bottom);
        _pager.HorizontalAlignment = HorizontalAlignment.Center;
        _pager.Margin = new Thickness(0, 8, 0, 0);
        Dock(root, _pager, Avalonia.Controls.Dock.Bottom);
        _scroll.SizeChanged += (_, _) => SizeTable();
        _scroll.Content = _content;
        root.Children.Add(Card(_scroll));
        Content = root;
        _search.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                FirstPage();
            }
        };
        _group.SelectionChanged += (_, _) => FirstPage();
        _activity.SelectionChanged += (_, _) => FirstPage();
        Closed += (_, _) => _db.Dispose();
        Reload();
    }

    private void Reload()
    {
        _rows = _db.Load();
        _book = new Book(_rows);
        _prices = _db.Prices();
        _db.ApplyCategories(_book);
        _quoteTimes = _db.QuoteTimes();
        PopulateMonths();
        _summary.Children.Clear();
        var holdings = _book.assets.Values.Where(p => p.qty != 0).ToList();
        var missing = holdings.Count(p => !_prices.ContainsKey(p.code));
        decimal? total = missing > 0 || _book.issues.Count > 0
            ? null
            : _book.cash + holdings.Sum(p => p.Units * _prices[p.code]);
        Stat("净入金", F(_book.net));
        Stat("流水现金", F(_book.cash));
        Stat("已实现交易盈亏", F(_book.real), false);
        Stat("税后股息及其他", F(_book.income), true);
        Stat("账户估值", F(total));
        Stat("累计总盈亏", F(total - _book.net));
        _status.Text = $"{_rows.Count} 笔交易    ·    {missing} 项缺报价    ·    本地账本    " +
                       string.Join("   ", _book.issues.Take(3));
        ToolTip.SetTip(_status, _db.DataSource + "\n" + string.Join("\n", _book.issues));
        Render();
        return;

        void Stat(string name, string value, bool? income = null)
        {
            var box = new StackPanel { Spacing = 10, Margin = new Thickness(15, 16) };
            var title = Label(name, 13);
            title.Foreground = Muted;
            var amount = Label(value, 21);
            amount.FontWeight = FontWeight.SemiBold;
            amount.Foreground = value.StartsWith("-") ? Loss :
                value == "—" ? Muted :
                _summary.Children.Count is 2 or 3 or 5 ? Green : Ink;
            box.Children.Add(title);
            box.Children.Add(new Viewbox
            {
                Child = amount,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left
            });
            Control child = box;
            if (income.HasValue)
            {
                title.Text += "   ›";
                title.Foreground = Green;
                var button = Btn(name, () => Dialog(name + "明细", Breakdown(income.Value), "关闭", cancel: false));
                button.Content = box;
                button.Padding = new Thickness(0);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                ToolTip.SetTip(button, "查看全部记录的收益构成");
                child = button;
            }

            var card = Card(child);
            card.Margin = new Thickness(0, 0, _summary.Children.Count == 5 ? 0 : 9, 0);
            _summary.Children.Add(card);
        }
    }

    private static string F(decimal? n)
    {
        return n?.ToString("N2") ?? "—";
    }

    private static string D(decimal n)
    {
        return n.ToString("0.#########");
    }

    private void OpenLedger(string? code = null, string? period = null)
    {
        var source = new Origin(_page, _search.Text, [.. _categories], _scroll.Offset);
        Go(2, code, period, source);
    }

    private void ReturnToOrigin()
    {
        if (_origin is not { } source)
        {
            return;
        }

        Go(source.Page, restore: source);
        // The filtered ledger can be shorter than the source table.
        UpdateLayout();
        _scroll.Offset = source.Offset;
    }

    private void Go(int i, string? code = null, string? period = null, Origin? from = null, Origin? restore = null)
    {
        _navigating = true;
        try
        {
            _page = i;
            _origin = from;
            _exact = code;
            _search.Text = restore?.Search ?? "";
            _group.SelectedIndex = 0;
            _categories.Clear();
            if (restore != null)
            {
                _categories.UnionWith(restore.Categories);
            }

            _activity.SelectedIndex = 0;
            if (period == null)
            {
                _month.SelectedIndex = 0;
            }
            else
            {
                _month.SelectedItem = period;
            }
        }
        finally
        {
            _navigating = false;
        }

        FirstPage();
    }

    private void SizeTable()
    {
        // Keep star columns under a finite constraint even inside a horizontal scroller.
        var minimum = _page switch
        {
            0 => 1178,
            1 => 977,
            2 => 1190,
            _ => 1014
        };
        _content.Width = Math.Max(minimum, _scroll.Bounds.Width - 1);
    }

    private void Render()
    {
        SizeTable();
        _tabs.Children.Clear();
        _back.IsVisible = _origin != null;
        if (_origin != null)
        {
            _back.Content = "← 返回" + Names[_origin.Page];
        }

        for (var i = 0; i < Names.Length; i++)
        {
            var k = i;
            var tab = Click(Names[i], () => Go(k));
            tab.Background = _page == i ? Tint : Brushes.Transparent;
            tab.Foreground = _page == i ? Green : Muted;
            tab.FontWeight = _page == i ? FontWeight.Bold : FontWeight.Normal;
            _tabs.Children.Add(tab);
        }

        _filters.Children.Clear();
        if (_page < 2)
        {
            CategoryChips();
        }

        if (_exact != null)
        {
            var chip = Click("证券 / 合约    " + _exact + "     ×", () =>
            {
                _exact = null;
                FirstPage();
            });
            chip.Background = Tint;
            chip.Foreground = Green;
            ToolTip.SetTip(chip, "移除证券筛选，保留分类和搜索");
            _filters.Children.Add(chip);
        }

        _filters.Children.Add(_countLabel);
        _content.Children.Clear();
        var term = _search.Text?.Trim() ?? "";
        decimal filteredCash = 0;
        var filteredCount = 0;

        if (_page < 2)
        {
            if (_page == 0)
            {
                Add("证券 / 合约", "持仓数量", "均价", "回本价", "成本", "报价", "市值", "浮动盈亏", "已实现", "税后分配", "总盈亏");
            }
            else
            {
                Add("证券 / 合约", "状态", "最后成交", "已实现", "税后分配", "合计");
            }

            foreach (var p in _book.assets.Values.Where(p => Match(p.code) && _page == 0 == (p.qty != 0))
                         .OrderByDescending(p => Math.Abs(p.basis)).ThenByDescending(p => p.last))
            {
                var link = AssetLink(p);
                if (_page == 1)
                {
                    Add(link, p.expired ? "已到期" : "已清仓", p.last.ToString("yyyy-MM-dd"), F(p.real), F(p.income),
                        F(p.real + p.income));
                    continue;
                }

                decimal? price = _prices.TryGetValue(p.code, out var n) ? n : null;
                var value = price * p.Units;
                var quote = Btn(price?.ToString("0.####") ?? "录入", () => Quote(p.code));
                ToolTip.SetTip(quote,
                    _quoteTimes.TryGetValue(p.code, out var stamp) ? "行情或录入时间  " + stamp + " UTC" : "手动填写报价");
                quote.Padding = new Thickness(9, 5);
                quote.Background = Tint;
                quote.Foreground = Green;
                Add(link, D(p.qty) + p.kind switch
                    {
                        "期权" => " 张",
                        "美国国债" => " 面值",
                        _ => ""
                    },
                    (p.basis / p.Units).ToString("F4"), ((p.basis - p.real) / p.Units).ToString("F4"), F(p.basis),
                    quote, F(value), F(value - p.basis), F(p.real), F(p.income),
                    F(value - p.basis + p.real + p.income));
            }
        }
        else if (_page == 2)
        {
            Add("入账日期", "证券 / 合约", "操作", "数量", "成交价", "净额", "添加时间（本地）", "添加方式", "备注", "");
            var filtered = _rows.AsEnumerable().Reverse().Where(t =>
                (_month.SelectedIndex <= 0 || t.Day.ToString("yyyy-MM") == _month.SelectedItem as string)
                && ActivityFilter.Matches(_activity.SelectedItem as string, t.Action) && Match(t.Symbol,
                    t.Action + " " + t.Note + " " + t.Method + " " + t.Day.ToString("yyyy-MM-dd"))).ToList();
            filteredCount = filtered.Count;
            filteredCash = filtered.Sum(t => t.Cash);
            foreach (var t in PageRows(filtered))
            {
                Add(t.Day.ToString("yyyy-MM-dd"), t.Symbol, t.Action, t.Qty == 0 ? "" : D(t.Qty),
                    t.Price == 0 ? "" : D(t.Price), F(t.Cash),
                    t.Added?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "未记录", t.Method, t.Note,
                    Btn("删除", () => Delete(t)));
            }
        }
        else
        {
            Add("月份", "净入金", "已实现交易盈亏", "股息及其他", "已实现合计", "月末现金");
            var monthly = new List<object[]>();
            var last = new Book([]);
            foreach (var m in _rows.GroupBy(t => t.Day.ToString("yyyy-MM")))
            {
                var next = new Book(_rows.TakeWhile(t => t.Day <= m.Last().Day));
                var jump = Click(m.Key + "   ›", () => OpenLedger(period: m.Key));
                jump.Foreground = Green;
                monthly.Add([
                    jump, F(next.net - last.net), F(next.real - last.real), F(next.income - last.income),
                    F(next.real + next.income - last.real - last.income), F(next.cash)
                ]);
                last = next;
            }

            foreach (var m in monthly.AsEnumerable().Reverse())
            {
                Add(m);
            }
        }

        _tools.IsVisible = _page != 3;
        _group.IsVisible = _activity.IsVisible = _month.IsVisible = _pager.IsVisible = _page == 2;
        var matches = _content.Children.Count - 1;
        _countLabel.Text = _page == 2
            ? $"匹配 {filteredCount} / {_rows.Count} 笔交易    ·    净额合计  {F(filteredCash)} USD"
            : $"{matches} 项";
        _filters.IsVisible = _page != 3;
        if (_rows.Count == 0)
        {
            _content.Children.Clear();
            _filters.IsVisible = _month.IsVisible = _pager.IsVisible = _tools.IsVisible = false;
            _content.Width = Math.Max(1, _scroll.Bounds.Width - 1);
            var welcome = new StackPanel
            {
                Spacing = 16,
                Margin = new Thickness(32),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            welcome.Children.Add(Label("开始记录你的投资", 22));
            welcome.Children.Add(Label("从嘉信导入 CSV 或 JSON 流水，或手动添加第一笔交易。"));
            welcome.Children.Add(Line(Btn("导入交易", () => Import(false), true), Btn("＋ 记一笔", Manual)));
            _content.Children.Add(welcome);
        }
        else if (matches == 0)
        {
            _pager.IsVisible = false;
            var reset = Line(Label("暂无匹配记录"));
            if (_categories.Count > 0 || term != "" || _exact != null || _activity.SelectedIndex > 0 ||
                _group.SelectedIndex > 0 || _month.SelectedIndex > 0)
            {
                reset.Children.Add(Click("清除筛选", () => Go(_page, from: _origin)));
            }

            _content.Children.Add(new Border { Child = reset, Padding = new Thickness(24) });
        }

        return;

        bool Match(string s, string more = "")
        {
            var kind = _book.assets.GetValueOrDefault(s)?.kind ?? "资金及其他";
            return (_categories.Count == 0 || _categories.Contains(kind))
                   && (_group.SelectedIndex <= 0 || kind == _group.SelectedItem?.ToString()) &&
                   (_exact == null || s == _exact)
                   && (s + " " + more).Contains(term, StringComparison.OrdinalIgnoreCase);
        }

        void Add(params object[] cells)
        {
            var heading = _content.Children.Count == 0;
            var line = new Grid { ColumnSpacing = 8 };
            for (var i = 0; i < cells.Length; i++)
            {
                var c = cells[i] as Control ?? Label(cells[i].ToString()!, heading ? 13 : 14);
                if (c is TextBlock text)
                {
                    text.TextTrimming = TextTrimming.CharacterEllipsis;
                    if (heading || text.Text == "—")
                    {
                        text.Foreground = Muted;
                    }
                    else if (text.Text!.StartsWith("-"))
                    {
                        text.Foreground = Loss;
                    }
                    else if (((_page == 0 && i >= 7) || (_page == 1 && i >= 3) || (_page == 2 && i == 5) ||
                              (_page == 3 && i == 4)) && decimal.TryParse(text.Text, out var number) &&
                             number > 0)
                    {
                        text.Foreground = Green;
                    }

                    if (!heading)
                    {
                        ToolTip.SetTip(text, text.Text);
                    }
                }

                var w = _page switch
                {
                    0 => i switch
                    {
                        0 => 200,
                        1 => 110,
                        _ => 84
                    },
                    1 => i == 0 ? 230 : 135,
                    2 => i switch { 0 => 96, 1 => 198, 2 => 144, 6 => 144, 7 => 90, 8 => 112, _ => 78 },
                    _ => 157
                };
                if ((i >= 2 && _page != 2) || (_page == 2 && i >= 3 && i <= 5))
                {
                    c.HorizontalAlignment = HorizontalAlignment.Right;
                }

                line.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(w, GridUnitType.Star)) { MinWidth = w });
                var cell = new Border { Child = c, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(cell, i);
                line.Children.Add(cell);
            }

            var row = new Border
            {
                Child = line,
                Padding = new Thickness(16, 6),
                MinHeight = heading ? 42 : 54,
                Background = heading ? Canvas : Surface,
                BorderBrush = Edge,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            if (!heading)
            {
                row.PointerEntered += (_, _) => row.Background = Hover;
                row.PointerExited += (_, _) => row.Background = Surface;
            }

            _content.Children.Add(row);
        }
    }
}
