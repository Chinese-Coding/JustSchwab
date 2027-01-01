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
using Microsoft.Extensions.Logging;

namespace JustSchwab.Views;

/// <summary>
/// 主窗口。MainWindow 是 partial class，拆在 Views/ 下多个文件里：
/// 本文件负责布局、导航和四个页面的表格；Appearance 配色与主题；Breakdown 收益明细；Categories 类别筛选；
/// DataTools “数据”菜单；Dialogs 弹窗、记账和导入；Holdings 持仓表头与排序；Monthly 月度汇总；Paging 分页；Quotes 报价。
/// </summary>
internal partial class MainWindow : Window
{
    private readonly ILogger<MainWindow> _logger;
    private readonly QuoteUpdate _quoteUpdate;
    private readonly HistoryFill _historyFill;
    private readonly Store _db;
    private readonly Func<DateOnly> _today;

    // todo: 如果后面交易很多的话, 全放在内存里面是否合适呢? 这是不是也是占用内存比较大的原因呢
    // _rows、_book、_prices 是当前账本的内存副本，Reload() 时整体刷新。
    private List<Trade> _rows = [];
    private Book _book = new([]);
    private Dictionary<string, decimal> _prices = new();
    private readonly StackPanel _content = new(), _tabs = CreateRowPanel(), _filters = CreateRowPanel(), _selects = CreateRowPanel();
    private readonly UniformGrid _summary = new() { Rows = 1, Columns = 7 };
    private readonly TextBlock _countLabel = CreateLabel("", 13);
    private static readonly string[] Names = ["当前持仓", "清仓与到期", "交易流水", "月度汇总"];

    /// <summary>
    /// 从某页跳到流水页时记下来源，供“返回”按钮还原。
    /// </summary>
    private record NavigationOrigin(int Page, string? Search, string[] Categories, Vector Offset);

    private NavigationOrigin? _origin;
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

    private readonly TextBlock _status = CreateLabel("");

    // _page：当前页（对应 Names 的下标）。_exact：只看某个证券时的代码。
    private int _page;
    private string? _exact;

    /// <summary>
    /// 以下几个是创建控件的小工具。Line：横向排列一组控件。
    /// </summary>
    private static StackPanel CreateRowPanel(params Control[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var x in items)
        {
            panel.Children.Add(x);
        }

        return panel;
    }

    /// <summary>创建指定字号的文本控件。</summary>
    private static TextBlock CreateLabel(string text, double size = 14)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    /// <summary>
    /// 异步按钮。操作抛出的异常在这里统一记日志并弹窗。
    /// </summary>
    private Button CreateTaskButton(string title, Func<Task> action, bool primary = false, string? operation = null)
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
                // 报价和估值按钮的标题可能是实际价格或金额。
                _logger.LogFailure($"操作未完成：{operation ?? title}", e);
                await ShowMessageAsync("操作未完成", e.Message);
            }
        };
        return b;
    }

    /// <summary>
    /// 同步版本的 Btn。
    /// </summary>
    private Button CreateButton(string title, Action f, bool primary = false)
    {
        return CreateTaskButton(title, () =>
        {
            f();
            return Task.CompletedTask;
        }, primary);
    }

    /// <summary>将控件停靠在面板指定的一侧。</summary>
    private static void Dock(DockPanel p, Control c, Dock side)
    {
        DockPanel.SetDock(c, side);
        p.Children.Add(c);
    }

    /// <summary>
    /// 构造界面：从上到下是标题栏、汇总卡片、页签和搜索、筛选栏、表格、分页、底部状态栏。
    /// </summary>
    public MainWindow(Store store, ILogger<MainWindow> logger, QuoteUpdate quoteUpdate, HistoryFill historyFill,
        bool? updateOnStartup = null, Func<DateOnly>? today = null,
        Func<string, DateOnly, DateOnly, Task<Dictionary<DateOnly, decimal>>>? history = null,
        AutomaticBackup? backup = null, SettingsService? settings = null)
    {
        _logger = logger;
        _quoteUpdate = quoteUpdate;
        _historyFill = historyFill;
        _db = store;
        _backup = backup;
        _settings = settings ?? new SettingsService(Path.GetDirectoryName(Path.GetFullPath(store.DataSource))!);
        if (_settings.Error != null)
        {
            Opened += async (_, _) => await ShowMessageAsync("配置读取失败", _settings.Error);
        }

        _today = today ?? Market.GetCurrentMarketDate;
        _history = history;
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
        ApplyPalette(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        ActualThemeVariantChanged += (_, _) => ApplyPalette(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        var root = new DockPanel { Margin = new Thickness(24, 18, 24, 12) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        Dock(header,
            CreateRowPanel(CreateTaskButton("持仓报价", () => ImportAsync(true)), CreateTaskButton("导入交易", () => ImportAsync(false)),
                CreateTaskButton("＋ 记一笔", EnterTradeAsync, true), CreateDataMenu()), Avalonia.Controls.Dock.Right);
        var brand = CreateLabel("JustSchwab", 23);
        brand.FontWeight = FontWeight.Bold;
        var currency = CreateLabel("个人账户   /   USD", 13);
        currency.Foreground = Muted;
        header.Children.Add(CreateRowPanel(CreateMark(), brand, currency));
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
        _back = CreateButton("返回", ReturnToOrigin);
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
        _refresh = CreateTaskButton("刷新报价", UpdateQuotesAsync);
        SetupQuotes(root, updateOnStartup ?? (_settings.Error == null && !_settings.Current.Quotes.Offline));
        _pager.HorizontalAlignment = HorizontalAlignment.Center;
        _pager.Margin = new Thickness(0, 8, 0, 0);
        _scroll.ScrollChanged += (_, _) => PinHeader();
        Dock(root, _pager, Avalonia.Controls.Dock.Bottom);
        _scroll.SizeChanged += (_, _) => SizeTable();
        _scroll.Content = _content;
        root.Children.Add(CreateCard(_scroll));
        Content = root;
        _search.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                GoToFirstPage();
            }
        };
        _group.SelectionChanged += (_, _) => GoToFirstPage();
        _activity.SelectionChanged += (_, _) => GoToFirstPage();
        _merge.IsCheckedChanged += (_, _) => GoToFirstPage();
        Reload(initial: true);
    }

    /// <summary>
    /// 库里的报价时间是 UTC，界面显示本机时区；无法解析时原样显示。
    /// </summary>
    private static string FormatLocalTime(string utc) =>
        DateTime.TryParse(utc, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : utc + " UTC";

    /// <summary>
    /// 重新从数据库读取、重算账本，并刷新汇总卡片和表格。任何写操作之后都要调用。
    /// </summary>
    private void Reload(bool initial = false)
    {
        _rows = _db.Load();
        _book = new Book(_rows);
        _prices = _db.GetLatestPrices();
        _closes = _db.GetClosingPrices();
        _db.ApplyCategories(_book);
        _quoteTimes = _db.GetQuoteTimes();
        if (!initial)
        {
            _backup?.RequestCheck();
        }

        PopulateMonths();
        _summary.Children.Clear();
        var (amountValue, profit, annualized, missing) = Portfolio.BuildSummary(_book, _prices, _today());
        var unknown = missing > 0 ? $"缺 {missing} 项报价" : _book.Issues.Count > 0 ? $"账本有 {_book.Issues.Count} 项待核对" : "";
        Stat("账户估值", FormatAmount(amountValue), hint: unknown);
        Stat("累计总盈亏", FormatAmount(profit), true, hint: unknown);
        var noRate = unknown != "" ? unknown : annualized == null ? "记录不足" : "";
        Stat("年化收益率", annualized?.ToString("P2") ?? "—", true, hint: noRate);
        ToolTip.SetTip(_summary.Children[^1],
            $"资金加权年化收益率（XIRR）：按每笔出入金的日期和当前账户估值计算。首笔出入金不满 {Returns.MinimumDays} 天时不显示。");
        Stat("已实现交易盈亏", FormatAmount(_book.RealizedGain), true, false);
        Stat("税后股息及其他", FormatAmount(_book.Income), true, true);
        Stat("净入金", FormatAmount(_book.NetDeposits));
        Stat("流水现金", FormatAmount(_book.Cash));
        _status.Text = $"{_rows.Count} 笔交易    ·    本地账本    " + string.Join("   ", _book.Issues.Take(3));
        ToolTip.SetTip(_status, _db.DataSource + "\n" + string.Join("\n", _book.Issues));
        Render();
        return;

        void Stat(string name, string value, bool gain = false, bool? income = null, string hint = "")
        {
            var box = new StackPanel { Spacing = 4, Margin = new Thickness(14, 10) };
            var title = CreateLabel(name, 12);
            title.Foreground = Muted;
            var amount = CreateLabel(value, 22);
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
                var note = CreateLabel(hint, 12);
                note.Foreground = Muted;
                figure = CreateRowPanel(figure, note);
            }

            box.Children.Add(title);
            box.Children.Add(figure);
            Control child = box;
            if (income.HasValue)
            {
                title.Text += "   ›";
                title.Foreground = Link;
                var button = CreateTaskButton(name, () => ShowDialogAsync(name + "明细", BuildBreakdown(income.Value), "关闭", cancel: false));
                button.Content = box;
                button.Background = Brushes.Transparent;
                button.CornerRadius = new CornerRadius(12);
                button.Padding = new Thickness(0);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                ToolTip.SetTip(button, "查看全部记录的收益构成");
                child = button;
            }

            var card = CreateCard(child, 12);
            card.Margin = new Thickness(0, 0, _summary.Children.Count == 6 ? 0 : 9, 0);
            _summary.Children.Add(card);
        }
    }

    /// <summary>
    /// 金额显示两位小数，空值显示“—”。
    /// </summary>
    private static string FormatAmount(decimal? amount)
    {
        return amount?.ToString("N2") ?? "—";
    }

    /// <summary>显示数量，省略末尾多余的零。</summary>
    private static string FormatQuantity(decimal quantity)
    {
        return quantity.ToString("0.#########");
    }

    /// <summary>
    /// 跳到交易流水页，可按证券或月份过滤。
    /// </summary>
    private void OpenLedger(string? code = null, string? period = null)
    {
        var source = new NavigationOrigin(_page, _search.Text, [.. _categories], _scroll.Offset);
        NavigateTo(2, code, period, source);
    }

    /// <summary>从流水明细返回之前的页面和筛选状态。</summary>
    private void ReturnToOrigin()
    {
        if (_origin is not { } source)
        {
            return;
        }

        NavigateTo(source.Page, restore: source);
        // The filtered ledger can be shorter than the source table.
        UpdateLayout();
        _scroll.Offset = source.Offset;
    }

    /// <summary>
    /// 切换页面并重置筛选条件。_navigating 为 true 时，控件变化事件不会重复触发刷新。
    /// </summary>
    private void NavigateTo(int i, string? code = null, string? period = null, NavigationOrigin? from = null, NavigationOrigin? restore = null)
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

        GoToFirstPage();
    }

    private const int ColumnGap = 12;

    /// <summary>
    /// 各页表格的列宽。
    /// </summary>
    private int[] GetColumnWidths()
    {
        return _page switch
        {
            0 => [180, 80, 74, 74, 74, 74, 74, 64, 74, 70, 74, 74, 74],
            1 => [230, 135, 135, 135, 135, 135],
            2 => [96, 198, 110, 78, 78, 92, 96, 220, 56],
            _ => [100, 96, 120, 96, 100, 130, 110, 100, 76, 120, 90]
        };
    }

    /// <summary>根据列宽和可见区域调整表格宽度。</summary>
    private void SizeTable()
    {
        // Keep star columns under a finite constraint even inside a horizontal scroller.
        var widths = GetColumnWidths();
        var minimum = widths.Sum() + ColumnGap * (widths.Length - 1) + 36;
        _content.Width = Math.Max(minimum, _scroll.Bounds.Width - 1);
    }

    /// <summary>
    /// The header stays inside the table so it scrolls sideways with its columns, and is shifted to stay on top.
    /// </summary>
    private void PinHeader()
    {
        if (_rows.Count > 0 && _content.Children.Count > 0)
        {
            _content.Children[0].RenderTransform = new TranslateTransform(0, _scroll.Offset.Y);
        }
    }

    /// <summary>
    /// 按当前页和筛选条件重画页签、筛选栏和表格。页号：0 持仓，1 清仓与到期，2 流水，3 月度汇总。
    /// </summary>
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
            var tab = CreateButton(Names[i], () => NavigateTo(k));
            tab.Background = _page == i ? Tint : Brushes.Transparent;
            tab.Foreground = _page == i ? Link : Muted;
            tab.FontWeight = _page == i ? FontWeight.Bold : FontWeight.Normal;
            _tabs.Children.Add(tab);
        }

        _filters.Children.Clear();
        if (_page < 2)
        {
            BuildCategoryChips();
        }

        if (_exact != null)
        {
            var chip = CreateButton("证券 / 合约    " + _exact + "     ×", () =>
            {
                _exact = null;
                GoToFirstPage();
            });
            chip.Background = Tint;
            chip.Foreground = Link;
            ToolTip.SetTip(chip, "移除证券筛选，保留分类和搜索");
            _filters.Children.Add(chip);
        }

        _filters.Children.Add(_countLabel);
        _content.Children.Clear();
        var term = _search.Text?.Trim() ?? "";
        LedgerSummary? ledger = null;
        var holdings = _page == 0 ? Portfolio.GetHoldings(_book, _prices) : [];

        switch (_page)
        {
            case 0:
            {
                Add(CreateSortHeader("证券 / 合约"), "持仓数量", "均价", "回本价", CreateSortHeader("成本"), "报价", CreateSortHeader("市值"),
                    CreateSortHeader("占比"), CreateSortHeader("浮动盈亏"),
                    CreateSortHeader("收益率"), CreateSortHeader("已实现"), CreateSortHeader("税后分配"), CreateSortHeader("总盈亏"));
                foreach (var h in SortHoldings(holdings.Where(h => Match(h.Position.Symbol))))
                {
                    var p = h.Position;
                    var link = CreateAssetLink(p);
                    var quote = CreateTaskButton(h.Price?.ToString("0.####") ?? "录入", () => EditQuoteAsync(p.Symbol), operation: "编辑报价");
                    quote.FontSize = 13;
                    ToolTip.SetTip(quote,
                        _quoteTimes.TryGetValue(p.Symbol, out var stamp) ? "行情或录入时间  " + FormatLocalTime(stamp) : "手动填写报价");
                    quote.Padding = new Thickness(8, 3);
                    quote.Background = Brushes.Transparent;
                    quote.Foreground = h.Price == null ? Link : Ink;
                    quote.BorderBrush = Edge;
                    quote.BorderThickness = new Thickness(1);
                    Add(link, FormatQuantity(p.Quantity) + p.Kind switch
                        {
                            "期权" => " 张",
                            "美国国债" => " 面值",
                            _ => ""
                        },
                        h.AveragePrice.ToString("F4"), h.BreakEvenPrice.ToString("F4"), FormatAmount(p.Basis),
                        quote, FormatAmount(h.Value), h.Share?.ToString("P1") ?? "—", FormatAmount(h.Floating), h.Return?.ToString("P1") ?? "—",
                        FormatAmount(p.RealizedGain), FormatAmount(p.Income), FormatAmount(h.Total));
                }

                break;
            }
            case 1:
            {
                Add("证券 / 合约", "状态", "最后成交", "已实现", "税后分配", "合计");
                foreach (var p in Portfolio.GetClosedPositions(_book))
                {
                    if (!Match(p.Symbol))
                    {
                        continue;
                    }

                    Add(CreateAssetLink(p), p.IsExpired ? "已到期" : "已清仓", p.LastTradeDate.ToString("yyyy-MM-dd"), FormatAmount(p.RealizedGain), FormatAmount(p.Income),
                        FormatAmount(p.RealizedTotal));
                }

                break;
            }
            case 2:
            {
                var merge = _merge.IsChecked == true;
                var feeTitle = merge ? "手续费/税费" : "手续费";
                Add("入账日期", "证券 / 合约", "操作", "数量", "成交价", feeTitle, "净额", "备注", "");
                var selected = _activity.SelectedItem as string;
                // 流水页新的在前。
                var newestFirst = new List<Trade>(_rows);
                newestFirst.Reverse();
                // 只看扣税时不合并，否则显示的会是税后股息。
                var lines = merge && selected != "股息扣税"
                    ? DividendMerge.BuildRows(newestFirst)
                    : [.. newestFirst.Select(t => new[] { t })];
                ledger = LedgerReport.Filter(lines, t =>
                {
                    var day = t.TradeDate.ToString("yyyy-MM-dd");
                    var inMonth = _month.SelectedIndex <= 0
                                  || t.TradeDate.ToString("yyyy-MM") == _month.SelectedItem as string;
                    var searchable = $"{t.Action} {GetActionName(t.Action)} {t.Note} {t.EntryMethod} {day}";
                    return inMonth && ActivityFilter.Matches(selected, t.Action) && Match(t.Symbol, searchable);
                });
                foreach (var (line, cash, fee) in GetPageRows(ledger.Lines))
                {
                    var t = line[0];
                    var merged = line.Length > 1;
                    var delete = CreateTaskButton("删除", () => DeleteTradeAsync(t));
                    delete.FontSize = 12;
                    delete.Padding = new Thickness(10, 4);
                    delete.Background = Brushes.Transparent;
                    delete.Foreground = Loss;
                    // Transparent rather than hidden, so that keyboard users can still tab to it.
                    delete.Opacity = 0;
                    delete.GotFocus += (_, _) => delete.Opacity = 1;
                    delete.LostFocus += (_, _) => delete.Opacity = 0;
                    Add(t.TradeDate.ToString("yyyy-MM-dd"), t.Symbol, GetActionName(t.Action), t.Quantity == 0 ? "" : FormatQuantity(t.Quantity),
                        t.Price == 0 ? "" : FormatQuantity(t.Price),
                        fee == 0 ? "" : FormatAmount(fee), FormatAmount(cash), t.Note,
                        // 合并行不提供删除，关闭合并后逐条删除。
                        merged ? CreateLabel("") : delete);
                    var meta = $"原始操作  {t.Action}\n添加方式  {t.EntryMethod}\n添加时间  " +
                               (t.InsertTime == default ? "未记录" : t.InsertTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                    if (merged)
                    {
                        meta = "合并记录\n" + string.Join("\n", line.Select(x => $"{GetActionName(x.Action)}  {FormatAmount(x.NetAmountInDollars)}")) +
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
                Add("月份", "净入金", "已实现交易盈亏", "股息及其他", "已实现合计", "未实现盈亏变动", "当月总盈亏", "月末现金", "手续费", "月末估值", "收益率");
                ToolTip.SetTip((Control)_content.Children[0],
                    "总盈亏 = 期末估值 − 期初估值 − 净入金，全年行按全年计算。\n" +
                    "未实现盈亏变动 = 总盈亏 − 已实现合计。\n" +
                    "收益率按资金加权计算，是这段时间的实际收益，不年化。本月和今年截至今天。");
                foreach (var row in BuildMonthlyRows())
                {
                    Add(row);
                }

                break;
            }
        }

        _search.IsVisible = _page != 3;
        _selects.IsVisible = _group.IsVisible = _activity.IsVisible = _month.IsVisible = _pager.IsVisible = _page == 2;
        var matches = _content.Children.Count - 1;
        var feeLabel = _merge.IsChecked == true ? "手续费/税费" : "手续费";
        _countLabel.Text = ledger != null
            ? $"匹配 {ledger.Count} / {_rows.Count} 笔交易    ·    净额合计  {FormatAmount(ledger.Cash)} USD    ·    {feeLabel}合计  {FormatAmount(ledger.Fees)} USD"
            : $"{matches} 项";
        if (ledger is { UnknownFees: > 0 })
        {
            _countLabel.Text += $"    ·    {ledger.UnknownFees} 笔买卖无手续费记录";
        }

        var unpriced = holdings.Count(h => h.Price == null);
        if (unpriced > 0)
        {
            _countLabel.Text += $"    ·    {unpriced} 项缺报价，未计入占比";
        }

        if (_page == 3)
        {
            _countLabel.Text = "";
            _filters.Children.Add(CreateFillButton());
            _filters.Children.Add(_fillStatus);
        }

        _filters.IsVisible = true;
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
            welcome.Children.Add(CreateLabel("开始记录你的投资", 22));
            welcome.Children.Add(CreateLabel("从嘉信导入 CSV 或 JSON 流水，或手动添加第一笔交易。"));
            welcome.Children.Add(CreateRowPanel(CreateTaskButton("导入交易", () => ImportAsync(false), true), CreateTaskButton("＋ 记一笔", EnterTradeAsync)));
            _content.Children.Add(welcome);
        }
        else if (matches == 0)
        {
            _pager.IsVisible = false;
            var reset = CreateRowPanel(CreateLabel("暂无匹配记录"));
            if (_categories.Count > 0 || term != "" || _exact != null || _activity.SelectedIndex > 0 ||
                _group.SelectedIndex > 0 || _month.SelectedIndex > 0)
            {
                reset.Children.Add(CreateButton("清除筛选", () => NavigateTo(_page, from: _origin)));
            }

            _content.Children.Add(new Border { Child = reset, Padding = new Thickness(24) });
        }

        return;

        // 一行是否通过类别、证券和搜索词筛选。
        bool Match(string s, string more = "")
        {
            var kind = _book.Assets.GetValueOrDefault(s)?.Kind ?? "资金及其他";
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
            var widths = GetColumnWidths();
            for (var i = 0; i < cells.Length; i++)
            {
                var c = cells[i] as Control ?? CreateLabel(cells[i].ToString()!, heading ? 13 : 14);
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
            return _page switch { 0 => i >= 8, 1 => i >= 3, 2 => false, _ => i is >= 2 and <= 6 or 10 };
        }

        bool NumberColumn(int i)
        {
            return _page switch { 0 => i >= 1, 1 => i >= 3, 2 => i is >= 3 and <= 6, _ => i >= 1 };
        }
    }
}
