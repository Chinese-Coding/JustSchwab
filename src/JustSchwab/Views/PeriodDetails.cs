using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.Utilities;

namespace JustSchwab.Views;

internal partial class MainWindow
{
    // 左右两栏需要的弹窗宽度，小于主窗口的最小宽度 950。
    private const double PeriodDialogWidth = 940;

    // 内容高度固定，两栏才能各自滚动；加上按钮和边距后不超过弹窗的最大高度 730。
    private const double PeriodBodyHeight = 590;

    // 明细右侧给滚动条留的空位，避免盖住金额。
    private const double ScrollBarGutter = 14;

    /// <summary>月度和年度共用的明细：上方是关键数字，左侧是统计项，右侧是所选项的明细。</summary>
    private Control BuildPeriodDetails(MonthlyReportRow row)
    {
        var details = MonthlyReport.BuildDetails(row, CreatePriceLookup);
        var body = new DockPanel { Height = PeriodBodyHeight };
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        var unit = CreateLabel("金额单位 USD   ·   点击左侧项目查看明细", 13);
        unit.Foreground = Muted;
        top.Children.Add(unit);
        if (row.Month.Book.Issues.Count > 0 || row.Opening.Book.Issues.Count > 0)
        {
            top.Children.Add(CreateLabel("账本有待核对项，相关估值和收益暂不可用。", 13));
        }

        top.Children.Add(CreateHeadlineCards(row));
        Dock(body, top, Avalonia.Controls.Dock.Top);

        var items = new StackPanel();
        var heading = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var lineScroll = new ScrollViewer();
        var right = new DockPanel { Margin = new Thickness(14, 10) };
        Dock(right, heading, Avalonia.Controls.Dock.Top);
        right.Children.Add(lineScroll);
        var selected = new List<Button>();
        // 重画右栏当前选中的项目，排序后调用。
        Action showSelected = () => { };
        // 未实现盈亏的排序方式，默认按本期变动从高到低。
        var sortByRate = false;
        var ascending = false;
        // 期末持仓的排序方式，默认按市值从高到低。
        var sortByShare = false;
        var valueAscending = false;

        AddGroupTitle("盈亏构成");
        var first = AddItem("已实现交易盈亏", row.Realized,
            () => ClosingLines(details.Closings), true);
        AddItem("股息及其他", row.Income, () => IncomeLines(details.Distributions), true);
        AddPlainRow("已实现合计", row.RealizedTotal, true);
        AddItem("未实现盈亏变动", row.UnrealizedChange,
            HoldingChangeLines, true);

        AddGroupTitle("持仓");
        var changed = details.Holdings.Count(c => GetQuantityChange(c) != 0);
        AddItem("持仓数量变化", null, QuantityLines, summary: $"{changed} 项变化");

        AddGroupTitle("账户");
        AddPlainRow("期初估值", row.OpeningValue);
        AddItem("净入金", row.NetDeposit, () => TradeLines(details.Transfers));
        AddItem("期末现金", row.Cash, CashLines);
        AddItem("手续费", row.Fees, () => TradeLines(details.Fees, true));
        AddItem("期末估值", row.Value, ValueLines);
        first();

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), ColumnSpacing = 14 };
        columns.Children.Add(CreateCard(new ScrollViewer { Content = items }, 12));
        var card = CreateCard(right, 12);
        Grid.SetColumn(card, 1);
        columns.Children.Add(card);
        body.Children.Add(columns);
        return body;

        IEnumerable<Control> HoldingChangeLines()
        {
            if (details.Holdings.Count == 0)
            {
                yield break;
            }

            yield return CreateHoldingRow("*,100,100,86,100", CreateLabel("证券 / 合约", 13), CreateLabel("期初浮盈亏", 13),
                CreateLabel("期末浮盈亏", 13), CreateSortButton("收益率", true), CreateSortButton("本期变动", false));
            var changes = new List<HoldingChange>(details.Holdings);
            changes.Sort((left, right) => CompareHoldingChanges(left, right, sortByRate, ascending));
            foreach (var change in changes)
            {
                yield return CreateHoldingChangeLine(change);
            }
        }

        Button CreateSortButton(string title, bool byRate)
        {
            var button = CreateColumnButton(title, sortByRate == byRate, ascending, () =>
            {
                // 再次点击同一列时反向，换列时从高到低。
                ascending = sortByRate == byRate && !ascending;
                sortByRate = byRate;
                showSelected();
            });
            button.Name = byRate ? "SortPeriodRate" : "SortPeriodChange";
            ToolTip.SetTip(button, byRate ? "期末浮盈亏 ÷ 剩余成本，不是本期收益率。点击排序" : "点击排序");
            return button;
        }

        IEnumerable<Control> QuantityLines()
        {
            if (details.Holdings.Count == 0)
            {
                yield break;
            }

            const string QuantityColumns = "*,100,100,100";
            yield return CreateHoldingRow(QuantityColumns, CreateLabel("证券 / 合约", 13), CreateLabel("期初数量", 13),
                CreateLabel("期末数量", 13), CreateLabel("增减", 13));
            // 有变化的排在前面。
            foreach (var change in details.Holdings.OrderBy(c => GetQuantityChange(c) == 0)
                         .ThenBy(c => c.Symbol, StringComparer.Ordinal))
            {
                var difference = GetQuantityChange(change);
                yield return CreateHoldingRow(QuantityColumns, CreateLabel(change.Symbol, 13),
                    CreateLabel(FormatQuantity(change.Opening?.Position.Quantity ?? 0), 13),
                    CreateLabel(FormatQuantity(change.Closing?.Position.Quantity ?? 0), 13),
                    CreateLabel((difference > 0 ? "+" : "") + FormatQuantity(difference), 13));
            }
        }

        IEnumerable<Control> CashLines()
        {
            yield return CreateDetailLine("期初现金", row.Opening.Book.Cash, isProfit: false);
            foreach (var line in TradeLines(row.Trades))
            {
                yield return line;
            }
        }

        IEnumerable<Control> ValueLines()
        {
            const string ValueColumns = "*,90,120,90";
            var holdings = new List<HoldingRow>();
            foreach (var change in details.Holdings)
            {
                if (change.Closing is { } holding)
                {
                    holdings.Add(holding);
                }
            }

            yield return CreateAllocationChart(row.Value, row.Cash, holdings);
            yield return CreateHoldingRow(ValueColumns, CreateLabel("证券 / 合约", 13), CreateLabel("期末数量", 13),
                CreateValueSortButton("市值", false), CreateValueSortButton("占比", true));

            // 任何一个持仓缺价格时，合计也未知。
            decimal? total = 0m;
            foreach (var holding in holdings)
            {
                total += holding.Value;
            }

            yield return CreateValueRow("持仓合计", "", total);
            yield return CreateValueRow("现金", "", row.Cash);
            holdings.Sort((left, right) => CompareHoldingValues(left, right, row.Value, sortByShare, valueAscending));
            foreach (var holding in holdings)
            {
                yield return CreateValueRow(holding.Position.Symbol, FormatQuantity(holding.Position.Quantity),
                    holding.Value);
            }

            Grid CreateValueRow(string name, string quantity, decimal? value)
            {
                var share = Valuation.CalculateAccountShare(value, row.Value);
                return CreateHoldingRow(ValueColumns, CreateLabel(name, 13), CreateLabel(quantity, 13),
                    CreateLabel(value == null ? "缺价格" : FormatAmount(value), 13),
                    CreateLabel(share?.ToString("P2") ?? "—", 13));
            }
        }

        Button CreateValueSortButton(string title, bool byShare)
        {
            var button = CreateColumnButton(title, sortByShare == byShare, valueAscending, () =>
            {
                // 再次点击同一列时反向，换列时从高到低。
                valueAscending = sortByShare == byShare && !valueAscending;
                sortByShare = byShare;
                showSelected();
            });
            button.Name = byShare ? "SortValueShare" : "SortValueAmount";
            ToolTip.SetTip(button, byShare ? "占期末估值（持仓加现金）的比例。点击排序" : "点击排序");
            return button;
        }

        void AddGroupTitle(string title)
        {
            var label = CreateLabel(title, 13);
            label.Foreground = Muted;
            label.FontWeight = FontWeight.SemiBold;
            label.Margin = new Thickness(12, 10, 12, 4);
            AddRow(label);
        }

        void AddRow(Control content) => items.Children.Add(CreateRuledRow(content));

        // 不能点击的行，左右留白与可点击项的内边距一致，让金额上下对齐。
        void AddPlainRow(string name, decimal? amount, bool isProfit = false)
        {
            var line = CreateAmountRow(name, amount, isProfit);
            line.Margin = new Thickness(12, 8);
            AddRow(line);
        }

        // 返回选中这一项的操作。全年现金流水可能很多，选中时才生成控件。
        Action AddItem(string name, decimal? amount, Func<IEnumerable<Control>> lines, bool isProfit = false,
            string? summary = null)
        {
            Button button = null!;
            button = CreateButton(name, Select);
            button.Content = CreateItemRow();
            button.Tag = name;
            button.Padding = new Thickness(12, 8);
            button.CornerRadius = default;
            button.Background = Brushes.Transparent;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            selected.Add(button);
            AddRow(button);
            return Select;

            void Select()
            {
                showSelected = Select;
                foreach (var other in selected)
                {
                    other.Background = other == button ? Tint : Brushes.Transparent;
                }

                var title = CreateItemRow();
                title.Margin = new Thickness(0, 0, ScrollBarGutter, 8);
                heading.Content = CreateRuledRow(title);

                var panel = new StackPanel { Name = "PeriodLines", Margin = new Thickness(0, 0, ScrollBarGutter, 0) };
                foreach (var line in lines())
                {
                    panel.Children.Add(CreateRuledRow(line));
                }

                if (panel.Children.Count == 0)
                {
                    panel.Children.Add(CreateLabel("暂无记录", 13));
                }

                lineScroll.Content = panel;
                lineScroll.Offset = default;
            }

            // summary 用于数量这类不是金额的项目。
            DockPanel CreateItemRow() =>
                summary == null ? CreateAmountRow(name, amount, isProfit) : CreateTextRow(name, summary, Ink);
        }
    }

    /// <summary>下方带一条横线的行，左右两栏共用，看起来像表格。</summary>
    private static Border CreateRuledRow(Control content) =>
        new() { Child = content, BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1) };

    /// <summary>弹窗顶部的总盈亏、收益率和期末估值卡片。</summary>
    private static Control CreateHeadlineCards(MonthlyReportRow row)
    {
        var cards = new UniformGrid { Rows = 1, Columns = 3, ColumnSpacing = 8 };
        cards.Children.Add(Card("总盈亏", FormatProfit(row.TotalProfit), GetProfitBrush(row.TotalProfit)));
        var rate = Card("收益率", row.Rate?.ToString("P2") ?? "—", GetProfitBrush((decimal?)row.Rate));
        ToolTip.SetTip(rate, "按出入金日期和金额加权计算，本期收益率不年化。");
        cards.Children.Add(rate);
        cards.Children.Add(Card("期末估值", FormatAmount(row.Value), row.Value == null ? Muted : Ink));
        return cards;

        static Border Card(string name, string value, IBrush brush)
        {
            var title = CreateLabel(name, 12);
            title.Foreground = Muted;
            var figure = CreateLabel(value, 20);
            figure.Foreground = brush;
            figure.FontWeight = FontWeight.SemiBold;
            var box = new StackPanel { Spacing = 4, Margin = new Thickness(12, 10) };
            box.Children.Add(title);
            // 金额很长时缩小字号，避免被卡片截断。
            box.Children.Add(new Viewbox
            {
                Child = figure,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left
            });
            return CreateCard(box, 12);
        }
    }

    /// <summary>左边名称、右边金额的一行。只有盈亏金额带正号和红绿色。</summary>
    private static DockPanel CreateAmountRow(string name, decimal? amount, bool isProfit)
    {
        var brush = isProfit ? GetProfitBrush(amount) : amount == null ? Muted : Ink;
        return CreateTextRow(name, isProfit ? FormatProfit(amount) : FormatAmount(amount), brush);
    }

    /// <summary>左边名称、右边内容的一行。</summary>
    private static DockPanel CreateTextRow(string name, string value, IBrush brush)
    {
        var line = new DockPanel();
        var figure = CreateLabel(value);
        figure.Foreground = brush;
        Dock(line, figure, Avalonia.Controls.Dock.Right);
        line.Children.Add(CreateLabel(name));
        return line;
    }

    /// <summary>盈利金额前加正号。</summary>
    private static string FormatProfit(decimal? amount) => (amount > 0 ? "+" : "") + FormatAmount(amount);

    /// <summary>盈利、亏损分别用绿色和红色，零和缺失值不强调。</summary>
    private static IBrush GetProfitBrush(decimal? amount) =>
        amount > 0 ? Green : amount < 0 ? Loss : amount == null ? Muted : Ink;

    /// <summary>带表头的流水列表，逐笔显示现金净额或手续费。没有流水时不返回任何行。</summary>
    private static IEnumerable<Control> TradeLines(IEnumerable<Trade> trades, bool fees = false, bool isProfit = false)
    {
        var hasHeading = false;
        foreach (var trade in trades)
        {
            if (!hasHeading)
            {
                yield return CreateTradeRow("日期", "证券 / 合约", "操作", fees ? "手续费" : "金额", Muted);
                hasHeading = true;
            }

            var amount = fees ? MoneyConverter.ConvertCentsToDollars(trade.FeeInCents!.Value) : trade.NetAmountInDollars;
            var brush = isProfit ? GetProfitBrush(amount) : Ink;
            yield return CreateTradeRow(trade.TradeDate.ToString("yyyy-MM-dd"), trade.Symbol,
                GetActionName(trade.Action), FormatAmount(amount), brush);
        }
    }

    /// <summary>流水列表的一行：日期、代码、操作、金额四列。</summary>
    private static Grid CreateTradeRow(string date, string symbol, string action, string amount, IBrush amountBrush)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("90,*,90,100"),
            ColumnSpacing = 10,
            Margin = new Thickness(0, 4)
        };
        string[] values = [date, symbol, action, amount];
        for (var i = 0; i < values.Length; i++)
        {
            var cell = CreateLabel(values[i], 13);
            cell.TextWrapping = TextWrapping.Wrap;
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }

        var figure = (TextBlock)row.Children[^1];
        figure.Foreground = amountBrush;
        figure.HorizontalAlignment = HorizontalAlignment.Right;
        return row;
    }

    /// <summary>股息及其他按证券汇总。</summary>
    private IEnumerable<Control> IncomeLines(IEnumerable<Trade> trades) =>
        SymbolGroupLines(BreakdownReport.GroupBySymbol(trades), items => TradeLines(items, isProfit: true));

    /// <summary>已实现交易盈亏按证券汇总。</summary>
    private IEnumerable<Control> ClosingLines(IEnumerable<TradeClosing> closings) =>
        SymbolGroupLines(BreakdownReport.GroupClosingsBySymbol(closings),
            items => items.Select(c => CreateClosingLine(c)));

    /// <summary>每个证券一行合计，金额从高到低；点击某一行展开逐笔明细。</summary>
    private IEnumerable<Control> SymbolGroupLines<T>(List<BreakdownGroup<T>> groups,
        Func<List<T>, IEnumerable<Control>> detailLines)
    {
        if (groups.Count == 0)
        {
            yield break;
        }

        yield return CreateGroupRow("证券 / 合约", "笔数", "金额", Muted);
        foreach (var group in groups.OrderByDescending(g => g.Total).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            yield return CreateSymbolGroup(group, detailLines(group.Items));
        }
    }

    /// <summary>一个证券的合计行，下面是默认收起的逐笔明细。</summary>
    private StackPanel CreateSymbolGroup<T>(BreakdownGroup<T> group, IEnumerable<Control> details)
    {
        var name = group.Key == "" ? "账户其他收支" : group.Key;
        var count = $"{group.Items.Count} 笔";
        var amount = FormatProfit(group.Total);
        var brush = GetProfitBrush(group.Total);
        var lines = new StackPanel { IsVisible = false, Margin = new Thickness(16, 0, 0, 0) };
        foreach (var line in details)
        {
            lines.Children.Add(new Border
                { Child = line, BorderBrush = Edge, BorderThickness = new Thickness(0, 1, 0, 0) });
        }

        Button button = null!;
        button = CreateButton(name, () =>
        {
            lines.IsVisible = !lines.IsVisible;
            button.Content = CreateGroupRow((lines.IsVisible ? "▾  " : "▸  ") + name, count, amount, brush);
        });
        button.Name = "SymbolGroup";
        button.Content = CreateGroupRow("▸  " + name, count, amount, brush);
        button.Padding = new Thickness(0);
        button.CornerRadius = default;
        button.Background = Brushes.Transparent;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return new StackPanel { Children = { button, lines } };
    }

    /// <summary>证券汇总表的一行：代码、笔数、金额三列。</summary>
    private static Grid CreateGroupRow(string name, string count, string amount, IBrush amountBrush)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,60,110"),
            ColumnSpacing = 10,
            Margin = new Thickness(0, 6)
        };
        string[] values = [name, count, amount];
        for (var i = 0; i < values.Length; i++)
        {
            var cell = CreateLabel(values[i], 13);
            cell.TextWrapping = TextWrapping.Wrap;
            if (i > 0)
            {
                cell.HorizontalAlignment = HorizontalAlignment.Right;
            }

            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }

        ((TextBlock)row.Children[^1]).Foreground = amountBrush;
        return row;
    }

    /// <summary>右栏表格里可点击排序的表头。</summary>
    private Button CreateColumnButton(string title, bool active, bool ascending, Action sort)
    {
        var button = CreateButton(active ? title + (ascending ? " ↑" : " ↓") : title, sort);
        button.FontSize = 13;
        button.Padding = new Thickness(0);
        button.Background = Brushes.Transparent;
        button.Foreground = active ? Ink : Muted;
        button.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
        return button;
    }

    /// <summary>按市值或占比比较两个持仓。无论升降序，缺值都排最后，同值按代码排序。</summary>
    private static int CompareHoldingValues(HoldingRow left, HoldingRow right, decimal? accountValue,
        bool byShare, bool ascending)
    {
        var a = byShare ? Valuation.CalculateAccountShare(left.Value, accountValue) : left.Value;
        var b = byShare ? Valuation.CalculateAccountShare(right.Value, accountValue) : right.Value;
        if (a.HasValue != b.HasValue)
        {
            return a.HasValue ? -1 : 1;
        }

        var order = Nullable.Compare(a, b);
        if (order == 0)
        {
            return string.CompareOrdinal(left.Position.Symbol, right.Position.Symbol);
        }

        return ascending ? order : -order;
    }

    /// <summary>按收益率或本期变动比较两个证券。无论升降序，缺值都排最后，同值按代码排序。</summary>
    private static int CompareHoldingChanges(HoldingChange left, HoldingChange right, bool byRate, bool ascending)
    {
        var a = byRate ? left.Closing?.Return : left.Change;
        var b = byRate ? right.Closing?.Return : right.Change;
        if (a.HasValue != b.HasValue)
        {
            return a.HasValue ? -1 : 1;
        }

        var order = Nullable.Compare(a, b);
        if (order == 0)
        {
            return string.CompareOrdinal(left.Symbol, right.Symbol);
        }

        return ascending ? order : -order;
    }

    /// <summary>一个证券的期初、期末浮盈亏，期末收益率和本期变动。</summary>
    private static Grid CreateHoldingChangeLine(HoldingChange change)
    {
        var start = change.Opening == null
            ? CreateLabel("无持仓", 13)
            : CreateProfitLabel(change.Opening.Floating);
        var end = change.Closing == null ? CreateLabel("已清仓", 13)
            : change.Closing.Price == null ? CreateLabel("缺价格", 13)
            : CreateProfitLabel(change.Closing.Floating);
        var rate = CreateLabel(change.Closing?.Return?.ToString("P2") ?? "—", 13);
        rate.Foreground = GetProfitBrush(change.Closing?.Return);
        return CreateHoldingRow("*,100,100,86,100", CreateLabel(change.Symbol, 13), start, end, rate,
            CreateProfitLabel(change.Change));
    }

    /// <summary>带正号和红绿色的盈亏金额。</summary>
    private static TextBlock CreateProfitLabel(decimal? amount)
    {
        var label = CreateLabel(FormatProfit(amount), 13);
        label.Foreground = GetProfitBrush(amount);
        return label;
    }

    /// <summary>期末数量减期初数量，未持有按零计。</summary>
    private static decimal GetQuantityChange(HoldingChange change) =>
        (change.Closing?.Position.Quantity ?? 0) - (change.Opening?.Position.Quantity ?? 0);

    /// <summary>持仓类表格的一行：第一列是代码，其余各列右对齐。</summary>
    private static Grid CreateHoldingRow(string columns, params Control[] cells)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(columns),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 6)
        };
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            if (i == 0 && cell is TextBlock symbol)
            {
                // 长合约名换行显示。
                symbol.TextWrapping = TextWrapping.Wrap;
            }
            else if (i > 0)
            {
                // 数字不能折行，放不下时缩小字号。
                if (cell is TextBlock)
                {
                    cell = new Viewbox { Child = cell, StretchDirection = StretchDirection.DownOnly };
                }

                cell.HorizontalAlignment = HorizontalAlignment.Right;
                cell.VerticalAlignment = VerticalAlignment.Center;
            }

            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }

        return row;
    }
}
