using System.Globalization;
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

// 主窗口。MainWindow 是 partial class，拆在 Views/ 下多个文件里：
// 本文件负责布局、导航和四个页面的表格；Appearance 配色与主题；Breakdown 收益明细；Categories 类别筛选；
// DataTools “数据”菜单；Dialogs 弹窗、记账和导入；Holdings 持仓计算与排序；Paging 分页；Quotes 报价。
internal partial class MainWindow : Window
{
    private readonly Store _db;

    // _rows、_book、_prices 是当前账本的内存副本，Reload() 时整体刷新。
    private List<Trade> _rows = [];
    private Book _book = new([]);
    private Dictionary<string, decimal> _prices = new();
    private readonly StackPanel _content = new(), _tabs = Line(), _filters = Line(), _selects = Line();
    private readonly UniformGrid _summary = new() { Rows = 1, Columns = 7 };
    private readonly TextBlock _countLabel = Label("", 13);
    private static readonly string[] Names = ["当前持仓", "清仓与到期", "交易流水", "月度汇总"];

    // 从某页跳到流水页时记下来源，供“返回”按钮还原。
    private record Origin(int Page, string? Search, string[] Categories, Vector Offset);

    private Origin? _origin;
    private readonly Button _back;
    private bool _navigating;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    // 流水页是否把再投资股息和预扣税合成一行。
    private readonly ToggleButton _merge = new()
    {
        Content = "合并股息与税",
        IsChecked = true,
        CornerRadius = new CornerRadius(8),
        VerticalAlignment = VerticalAlignment.Center
    };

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

    // _page：当前页（对应 Names 的下标）。_exact：只看某个证券时的代码。
    private int _page;
    private string? _exact;

    // 以下几个是创建控件的小工具。Line：横向排列一组控件。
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

    // 异步按钮。操作抛出的异常在这里统一记日志并弹窗。
    private Button Btn(string title, Func<Task> action, bool primary = false)
    {
        var b = new Button
        {
            Content = title,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(13, 8),
            VerticalAlignment = VerticalAlignment.Center,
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
                Log.Error("操作未完成：" + title, e);
                await Message("操作未完成", e.Message);
            }
        };
        return b;
    }

    // 同步版本的 Btn。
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

    // 构造界面：从上到下是标题栏、汇总卡片、页签和搜索、筛选栏、表格、分页、底部状态栏。
    public MainWindow(Store store, bool? updateOnStartup = null)
    {
        _db = store;
        _content.Name = "LedgerTable";
        _countLabel.Name = "ResultCount";
        _month.Name = "MonthFilter";
        _activity.Name = "ActivityFilter";
        _merge.Name = "MergeDividends";
        _pager.Name = "Pager";
        _scroll.Name = "TableScroll";

        Width = 1290;
        Height = 825;
        MinWidth = 950;
        MinHeight = 580;
        Title = "JustSchwab   ·   嘉信投资账本";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://JustSchwab/Assets/justschwab-icon.png")));
        Decorate(this);
        Palette(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        ActualThemeVariantChanged += (_, _) => Palette(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        var root = new DockPanel { Margin = new Thickness(24, 18, 24, 12) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        Dock(header,
            Line(Btn("持仓报价", () => Import(true)), Btn("导入交易", () => Import(false)),
                Btn("＋ 记一笔", Manual, true), DataMenu()), Avalonia.Controls.Dock.Right);
        var brand = Label("JustSchwab", 23);
        brand.FontWeight = FontWeight.Bold;
        var currency = Label("个人账户   /   USD", 13);
        currency.Foreground = Muted;
        header.Children.Add(Line(Mark(), brand, currency));
        Dock(root, header, Avalonia.Controls.Dock.Top);
        Dock(root, _summary, Avalonia.Controls.Dock.Top);
        var toolbar = new DockPanel { Margin = new Thickness(0, 14, 0, 10) };
        _search.CornerRadius = _group.CornerRadius = new CornerRadius(8);
        _search.VerticalAlignment = VerticalAlignment.Center;
        Dock(toolbar, _search, Avalonia.Controls.Dock.Right);
        _tabs.Spacing = 4;
        toolbar.Children.Add(_tabs);
        Dock(root, toolbar, Avalonia.Controls.Dock.Top);
        _countLabel.Foreground = Muted;
        var filterBar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        _back = Click("返回", ReturnToOrigin);
        _back.Name = "BackButton";
        _back.Margin = new Thickness(0, 0, 12, 0);
        _back.Foreground = Link;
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
        _selects.Children.AddRange([_merge, _activity, _group, _month]);
        Dock(filterBar, _selects, Avalonia.Controls.Dock.Right);
        filterBar.Children.Add(_filters);
        Dock(root, filterBar, Avalonia.Controls.Dock.Top);
        _refresh = Btn("刷新报价", UpdateQuotes);
        SetupQuotes(root, updateOnStartup ?? !File.Exists(Offline));
        _pager.HorizontalAlignment = HorizontalAlignment.Center;
        _pager.Margin = new Thickness(0, 8, 0, 0);
        _scroll.ScrollChanged += (_, _) => PinHeader();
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
        _merge.IsCheckedChanged += (_, _) => FirstPage();
        Closed += (_, _) => _db.Dispose();
        Reload();
    }

    // 库里的报价时间是 UTC，界面显示本机时区；无法解析时原样显示。
    private static string LocalTime(string utc) =>
        DateTime.TryParse(utc, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : utc + " UTC";

    // 重新从数据库读取、重算账本，并刷新汇总卡片和表格。任何写操作之后都要调用。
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
        // 账户估值 = 流水现金 + 持仓市值。缺报价或有待核对项时不显示，避免给出错误数字。
        decimal? total = missing > 0 || _book.issues.Count > 0
            ? null
            : _book.cash + holdings.Sum(p => p.Units * _prices[p.code]);
        var unknown = missing > 0 ? $"缺 {missing} 项报价" : _book.issues.Count > 0 ? $"账本有 {_book.issues.Count} 项待核对" : "";
        Stat("账户估值", F(total), hint: unknown);
        Stat("累计总盈亏", F(total - _book.net), true, hint: unknown);
        var today = Market.Today();
        double? rate = total is { } value ? Returns.Annualized(_book.transfers, value, today) : null;
        var noRate = unknown != "" ? unknown : rate == null ? "记录不足" : "";
        Stat("年化收益率", rate?.ToString("P2") ?? "—", true, hint: noRate);
        ToolTip.SetTip(_summary.Children[^1],
            $"资金加权年化收益率（XIRR）：按每笔出入金的日期和当前账户估值计算。首笔出入金不满 {Returns.MinimumDays} 天时不显示。");
        Stat("已实现交易盈亏", F(_book.real), true, false);
        Stat("税后股息及其他", F(_book.income), true, true);
        Stat("净入金", F(_book.net));
        Stat("流水现金", F(_book.cash));
        _status.Text = $"{_rows.Count} 笔交易    ·    本地账本    " + string.Join("   ", _book.issues.Take(3));
        ToolTip.SetTip(_status, _db.DataSource + "\n" + string.Join("\n", _book.issues));
        Render();
        return;

        void Stat(string name, string value, bool gain = false, bool? income = null, string hint = "")
        {
            var box = new StackPanel { Spacing = 4, Margin = new Thickness(14, 10) };
            var title = Label(name, 12);
            title.Foreground = Muted;
            var amount = Label(value, 22);
            amount.FontWeight = FontWeight.SemiBold;
            amount.Foreground = value == "—" ? Muted : !gain ? Ink : value.StartsWith("-") ? Loss : Green;
            // A Viewbox only shrinks long amounts when nothing gives it unlimited width, such as a horizontal panel.
            Control figure = new Viewbox
            {
                Child = amount,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            if (value == "—" && hint != "")
            {
                var note = Label(hint, 12);
                note.Foreground = Muted;
                figure = Line(figure, note);
            }

            box.Children.Add(title);
            box.Children.Add(figure);
            Control child = box;
            if (income.HasValue)
            {
                title.Text += "   ›";
                title.Foreground = Link;
                var button = Btn(name, () => Dialog(name + "明细", Breakdown(income.Value), "关闭", cancel: false));
                button.Content = box;
                button.Background = Brushes.Transparent;
                button.CornerRadius = new CornerRadius(12);
                button.Padding = new Thickness(0);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                ToolTip.SetTip(button, "查看全部记录的收益构成");
                child = button;
            }

            var card = Card(child, 12);
            card.Margin = new Thickness(0, 0, _summary.Children.Count == 6 ? 0 : 9, 0);
            _summary.Children.Add(card);
        }
    }

    // F：金额格式，空值显示“—”。D：数量格式，去掉多余的 0。
    private static string F(decimal? n)
    {
        return n?.ToString("N2") ?? "—";
    }

    private static string D(decimal n)
    {
        return n.ToString("0.#########");
    }

    // 跳到交易流水页，可按证券或月份过滤。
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

    // 切换页面并重置筛选条件。_navigating 为 true 时，控件变化事件不会重复触发刷新。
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

    private const int ColumnGap = 12;

    // 各页表格的列宽。
    private int[] Widths()
    {
        return _page switch
        {
            0 => [180, 80, 74, 74, 74, 74, 74, 64, 74, 70, 74, 74, 74],
            1 => [230, 135, 135, 135, 135, 135],
            2 => [96, 198, 110, 78, 78, 92, 96, 220, 56],
            _ => [157, 157, 157, 157, 157, 157, 110]
        };
    }

    private void SizeTable()
    {
        // Keep star columns under a finite constraint even inside a horizontal scroller.
        var widths = Widths();
        var minimum = widths.Sum() + ColumnGap * (widths.Length - 1) + 36;
        _content.Width = Math.Max(minimum, _scroll.Bounds.Width - 1);
    }

    // The header stays inside the table so it scrolls sideways with its columns, and is shifted to stay on top.
    private void PinHeader()
    {
        if (_rows.Count > 0 && _content.Children.Count > 0)
        {
            _content.Children[0].RenderTransform = new TranslateTransform(0, _scroll.Offset.Y);
        }
    }

    // 按当前页和筛选条件重画页签、筛选栏和表格。页号：0 持仓，1 清仓与到期，2 流水，3 月度汇总。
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
            tab.Foreground = _page == i ? Link : Muted;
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
            chip.Foreground = Link;
            ToolTip.SetTip(chip, "移除证券筛选，保留分类和搜索");
            _filters.Children.Add(chip);
        }

        _filters.Children.Add(_countLabel);
        _content.Children.Clear();
        var term = _search.Text?.Trim() ?? "";
        decimal filteredCash = 0;
        var filteredCount = 0;
        decimal filteredFees = 0;
        var unknownFees = 0;

        switch (_page)
        {
            case 0:
            {
                Add(SortHeader("证券 / 合约"), "持仓数量", "均价", "回本价", SortHeader("成本"), "报价", SortHeader("市值"),
                    SortHeader("占比"), SortHeader("浮动盈亏"),
                    SortHeader("收益率"), SortHeader("已实现"), SortHeader("税后分配"), SortHeader("总盈亏"));
                foreach (var h in Sorted(Holdings().Where(h => Match(h.Position.code))))
                {
                    var p = h.Position;
                    var link = AssetLink(p);
                    var quote = Btn(h.Price?.ToString("0.####") ?? "录入", () => Quote(p.code));
                    quote.FontSize = 13;
                    ToolTip.SetTip(quote,
                        _quoteTimes.TryGetValue(p.code, out var stamp) ? "行情或录入时间  " + LocalTime(stamp) : "手动填写报价");
                    quote.Padding = new Thickness(8, 3);
                    quote.Background = Brushes.Transparent;
                    quote.Foreground = h.Price == null ? Link : Ink;
                    quote.BorderBrush = Edge;
                    quote.BorderThickness = new Thickness(1);
                    Add(link, D(p.qty) + p.kind switch
                        {
                            "期权" => " 张",
                            "美国国债" => " 面值",
                            _ => ""
                        },
                        // 均价 = 成本 ÷ 单位数；回本价再扣掉这只证券的已实现盈亏。
                        (p.basis / p.Units).ToString("F4"), ((p.basis - p.real) / p.Units).ToString("F4"), F(p.basis),
                        quote, F(h.Value), h.Share?.ToString("P1") ?? "—", F(h.Floating), h.Return?.ToString("P1") ?? "—",
                        F(p.real), F(p.income), F(h.Total));
                }

                break;
            }
            case 1:
            {
                Add("证券 / 合约", "状态", "最后成交", "已实现", "税后分配", "合计");
                foreach (var p in _book.assets.Values.Where(p => p.qty == 0 && Match(p.code))
                             .OrderByDescending(p => Math.Abs(p.basis)).ThenByDescending(p => p.last))
                {
                    Add(AssetLink(p), p.expired ? "已到期" : "已清仓", p.last.ToString("yyyy-MM-dd"), F(p.real), F(p.income),
                        F(p.real + p.income));
                }

                break;
            }
            case 2:
            {
                var merge = _merge.IsChecked == true;
                var feeTitle = merge ? "手续费/税费" : "手续费";
                Add("入账日期", "证券 / 合约", "操作", "数量", "成交价", feeTitle, "净额", "备注", "");
                var selected = _activity.SelectedItem as string;
                var all = _rows.AsEnumerable().Reverse().ToList();
                // 只看扣税时不合并，否则显示的会是税后股息。
                var lines = merge && selected != "股息扣税"
                    ? DividendMerge.Rows(all)
                    : all.Select(t => new[] { t }).ToList();
                // 合并行里任意一条符合筛选，就整行保留，避免只显示税前金额。
                var filtered = lines.Where(line => line.Any(t =>
                    (_month.SelectedIndex <= 0 || t.Day.ToString("yyyy-MM") == _month.SelectedItem as string)
                    && ActivityFilter.Matches(selected, t.Action) && Match(t.Symbol,
                        t.Action + " " + ActionName(t.Action) + " " + t.Note + " " + t.Method + " " +
                        t.Day.ToString("yyyy-MM-dd")))).ToList();
                var included = filtered.SelectMany(line => line).ToList();
                filteredCount = included.Count;
                filteredCash = included.Sum(t => t.Cash);
                // 合并行的税款计入这一列，支出记为正数。
                filteredFees = included.Sum(t => t.Fee ?? 0) / 100m
                               - filtered.Where(line => line.Length > 1).SelectMany(line => line)
                                   .Where(t => DividendMerge.Tax(t.Action)).Sum(t => t.Cash);
                unknownFees = included.Count(t => Book.Side(t.Action) != 0 && t.Fee == null);
                foreach (var line in PageRows(filtered))
                {
                    var t = line[0];
                    var merged = line.Length > 1;
                    var fee = line.Sum(x => x.Fee ?? 0) / 100m
                              - (merged ? line.Where(x => DividendMerge.Tax(x.Action)).Sum(x => x.Cash) : 0);
                    var delete = Btn("删除", () => Delete(t));
                    delete.FontSize = 12;
                    delete.Padding = new Thickness(10, 4);
                    delete.Background = Brushes.Transparent;
                    delete.Foreground = Loss;
                    // Transparent rather than hidden, so that keyboard users can still tab to it.
                    delete.Opacity = 0;
                    delete.GotFocus += (_, _) => delete.Opacity = 1;
                    delete.LostFocus += (_, _) => delete.Opacity = 0;
                    Add(t.Day.ToString("yyyy-MM-dd"), t.Symbol, ActionName(t.Action), t.Qty == 0 ? "" : D(t.Qty),
                        t.Price == 0 ? "" : D(t.Price),
                        fee == 0 ? "" : F(fee), F(line.Sum(x => x.Cash)), t.Note,
                        // 合并行不提供删除，关闭合并后逐条删除。
                        merged ? Label("") : delete);
                    var meta = $"原始操作  {t.Action}\n添加方式  {t.Method}\n添加时间  " +
                               (t.Added?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "未记录");
                    if (merged)
                    {
                        meta = "合并记录\n" + string.Join("\n", line.Select(x => $"{ActionName(x.Action)}  {F(x.Cash)}")) +
                               "\n关闭“合并股息与税”后可逐条删除\n\n" + meta;
                    }

                    var row = (Border)_content.Children[^1];
                    ToolTip.SetTip(row, meta);
                    foreach (var cell in ((Grid)row.Child!).Children.OfType<Border>())
                    {
                        if (cell.Child is TextBlock value)
                        {
                            ToolTip.SetTip(value, value.Text + "\n\n" + meta);
                        }
                    }

                    row.PointerEntered += (_, _) => delete.Opacity = 1;
                    row.PointerExited += (_, _) => delete.Opacity = 0;
                }

                break;
            }
            default:
            {
                Add("月份", "净入金", "已实现交易盈亏", "股息及其他", "已实现合计", "月末现金", "手续费");
                var monthly = new List<object[]>();
                var last = new Book([]);
                // 每月用“截至月末的账本”减“截至上月末的账本”得到当月数字。
                foreach (var m in _rows.GroupBy(t => t.Day.ToString("yyyy-MM")))
                {
                    var next = new Book(_rows.TakeWhile(t => t.Day <= m.Last().Day));
                    var jump = Click(m.Key + "   ›", () => OpenLedger(period: m.Key));
                    jump.Foreground = Link;
                    jump.Background = Brushes.Transparent;
                    jump.Padding = new Thickness(0, 5);
                    monthly.Add([
                        jump, F(next.net - last.net), F(next.real - last.real), F(next.income - last.income),
                        F(next.real + next.income - last.real - last.income), F(next.cash),
                        // 当月一笔手续费记录都没有时显示“—”，避免误读为零。
                        m.All(t => t.Fee == null) ? "—" : F(m.Sum(t => t.Fee ?? 0) / 100m)
                    ]);
                    last = next;
                }

                foreach (var m in monthly.AsEnumerable().Reverse())
                {
                    Add(m);
                }

                break;
            }
        }

        _search.IsVisible = _page != 3;
        _selects.IsVisible = _group.IsVisible = _activity.IsVisible = _month.IsVisible = _pager.IsVisible = _page == 2;
        var matches = _content.Children.Count - 1;
        _countLabel.Text = _page == 2
            ? $"匹配 {filteredCount} / {_rows.Count} 笔交易    ·    净额合计  {F(filteredCash)} USD    ·    {(_merge.IsChecked == true ? "手续费/税费" : "手续费")}合计  {F(filteredFees)} USD"
            : $"{matches} 项";
        if (_page == 2 && unknownFees > 0)
        {
            _countLabel.Text += $"    ·    {unknownFees} 笔买卖无手续费记录";
        }

        var unpriced = _page == 0 ? Holdings().Count(h => h.Price == null) : 0;
        if (unpriced > 0)
        {
            _countLabel.Text += $"    ·    {unpriced} 项缺报价，未计入占比";
        }

        _filters.IsVisible = _page != 3;
        if (_rows.Count == 0)
        {
            _content.Children.Clear();
            _filters.IsVisible = _selects.IsVisible = _month.IsVisible = _pager.IsVisible = _search.IsVisible = false;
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

        // 一行是否通过类别、证券和搜索词筛选。
        bool Match(string s, string more = "")
        {
            var kind = _book.assets.GetValueOrDefault(s)?.kind ?? "资金及其他";
            return (_categories.Count == 0 || _categories.Contains(kind))
                   && (_group.SelectedIndex <= 0 || kind == _group.SelectedItem?.ToString()) &&
                   (_exact == null || s == _exact)
                   && (s + " " + more).Contains(term, StringComparison.OrdinalIgnoreCase);
        }

        // 往表格加一行；第一次调用生成的是表头。cells 可以是文字或控件。
        void Add(params object[] cells)
        {
            var heading = _content.Children.Count == 0;
            var line = new Grid { ColumnSpacing = ColumnGap };
            var widths = Widths();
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
                    else if (ProfitColumn(i) && decimal.TryParse(text.Text!.TrimEnd('%'), out var number) && number != 0)
                    {
                        text.Foreground = number > 0 ? Green : Loss;
                    }

                    if (!heading)
                    {
                        ToolTip.SetTip(text, text.Text);
                    }
                }

                var w = widths[i];
                if (NumberColumn(i))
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
                Padding = new Thickness(16, 3, 20, 3),
                MinHeight = heading ? 36 : 42,
                ZIndex = heading ? 1 : 0,
                Background = Surface,
                BorderBrush = Edge,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            if (!heading)
            {
                row.PointerEntered += (_, _) => row.Background = Hover;
                row.PointerExited += (_, _) => row.Background = Surface;
            }

            _content.Children.Add(row);
            if (heading)
            {
                PinHeader();
            }
        }

        // ProfitColumn：需要按盈亏着色的列。NumberColumn：需要右对齐的列。
        bool ProfitColumn(int i)
        {
            return _page switch { 0 => i >= 8, 1 => i >= 3, 2 => false, _ => i is >= 2 and <= 4 };
        }

        bool NumberColumn(int i)
        {
            return _page switch { 0 => i >= 1, 1 => i >= 3, 2 => i is >= 3 and <= 6, _ => i >= 1 };
        }
    }
}
