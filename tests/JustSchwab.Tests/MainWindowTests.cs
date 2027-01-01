using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(JustSchwab.Tests.TestApp))]

namespace JustSchwab.Tests;

public class TestApp : Application
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }
}

public class MainWindowTests
{
    private const string Contract = "ABC 01/16/2026 40.00 P";

    private static List<Trade> Sample()
    {
        var rows = new List<Trade>();

        void Add(int month, string action, string symbol, decimal quantity, long cents, string note = "")
        {
            rows.Add(new Trade(new DateOnly(2026, month, 5), action, symbol, quantity, 0, cents, note, "CSV"));
        }

        Add(1, "Buy", "ABC", 1, -1000, "ABC CORP");
        Add(1, "Buy", "XYZ", 2, -2000, "XYZ ETF");
        Add(1, "Sell to Open", Contract, 1, 200);
        Add(2, "Expired", Contract, 1, 0);
        Add(2, "Cash Dividend", "XYZ", 0, 100);
        Add(2, "NRA Tax Adj", "XYZ", 0, -10);
        Add(3, "Reinvest Dividend", "ABC", 0, 50);
        Add(3, "Reinvest Shares", "ABC", .05m, -50);
        for (var i = 0; i < 20; i++)
        {
            Add(1 + i % 12, "Wire Received", "", 0, 1000);
        }

        return rows;
    }

    private sealed class Screen : IDisposable
    {
        private readonly TempLedger _ledger = new();
        private readonly Store _store;
        public readonly MainWindow Window;

        public Screen(bool empty = false, Dictionary<string, decimal>? prices = null,
            Func<string, DateOnly, DateOnly, Task<Dictionary<DateOnly, decimal>>>? history = null)
        {
            _store = TestServices.OpenStore(_ledger.FileName);
            if (!empty)
            {
                _store.Save(Sample());
            }

            if (prices != null)
            {
                _store.Save([], prices: prices);
            }

            Window = TestServices.CreateWindow(_store, () => new DateOnly(2026, 12, 29), history);
            Window.Show();
            Window.UpdateLayout();
        }

        public IEnumerable<T> All<T>()
        {
            return Window.GetLogicalDescendants().OfType<T>();
        }

        public T Find<T>(string name) where T : Control
        {
            return All<T>().Single(c => c.Name == name);
        }

        public StackPanel Table => Find<StackPanel>("LedgerTable");
        public string Summary => Find<TextBlock>("ResultCount").Text!;

        public void Click(string caption)
        {
            var button = All<Button>().Single(b => b.IsVisible && Equals(b.Content, caption));
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Window.UpdateLayout();
        }

        public void CheckRows(int count)
        {
            Window.UpdateLayout();
            Assert.Equal(count + 1, Table.Children.Count);
            Assert.True(Table.Bounds.Width > 0);
        }

        public void Dispose()
        {
            Window.Close();
            _store.Dispose();
            _ledger.Dispose();
        }
    }

    [AvaloniaFact]
    public void HoldingsSortByValueAndShowShareOfPortfolio()
    {
        using var screen = new Screen(prices: new Dictionary<string, decimal> { ["ABC"] = 100, ["XYZ"] = 10 });

        string[] Cells(int row)
        {
            return
            [
                .. ((Grid)((Border)screen.Table.Children[row]).Child!).Children
                .Select(c => ((Border)c).Child is TextBlock text ? text.Text! : "")
            ];
        }

        // ABC is worth 1.05 * 100 = 105 and XYZ 2 * 10 = 20.
        Assert.Equal("105.00", Cells(1)[6]);
        Assert.Equal(0.84m.ToString("P1"), Cells(1)[7]);
        Assert.Equal(0.16m.ToString("P1"), Cells(2)[7]);
        screen.Click("市值 ↓");
        Assert.Equal("20.00", Cells(1)[6]);
        // Filtering keeps the share relative to the whole portfolio.
        screen.All<TextBox>().Single().Text = "XY";
        screen.CheckRows(1);
        Assert.Equal(0.16m.ToString("P1"), Cells(1)[7]);
    }

    [AvaloniaFact]
    public void HoldingsSortByFloatingReturn()
    {
        using var screen = new Screen(prices: new Dictionary<string, decimal> { ["ABC"] = 100, ["XYZ"] = 8 });

        string Return(int row)
        {
            var cell = ((Grid)((Border)screen.Table.Children[row]).Child!).Children[9];
            return ((TextBlock)((Border)cell).Child!).Text!;
        }

        // ABC: (105 - 10.50) / 10.50; XYZ: (16 - 20) / 20.
        screen.Click("收益率");
        Assert.Equal(9m.ToString("P1"), Return(1));
        Assert.Equal((-.2m).ToString("P1"), Return(2));
        screen.Click("收益率 ↓");
        Assert.Equal((-.2m).ToString("P1"), Return(1));
    }

    [AvaloniaFact]
    public void MonthlyReturnsAppearAfterFillingHistory()
    {
        var asked = new List<string>();
        // 每个工作日都有价：股票 10，期权 0.01。
        using var screen = new Screen(prices: new Dictionary<string, decimal> { ["ABC"] = 10, ["XYZ"] = 10 },
            history: (ticker, from, to) =>
            {
                asked.Add(ticker);
                var bars = new Dictionary<DateOnly, decimal>();
                for (var day = from; day <= to; day = day.AddDays(1))
                {
                    if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                    {
                        bars[day] = ticker.StartsWith("O:") ? .01m : 10;
                    }
                }

                return Task.FromResult(bars);
            });

        string Cell(int row, int column)
        {
            var cell = ((Grid)((Border)screen.Table.Children[row]).Child!).Children[column];
            return ((Border)cell).Child switch
            {
                Button button => (string)button.Content!,
                var text => ((TextBlock)text!).Text!
            };
        }

        screen.Click("月度汇总");
        // 第 1 行是全年，第 13 行是 1 月。
        Assert.Equal("未实现盈亏变动", Cell(0, 5));
        Assert.Equal("当月总盈亏", Cell(0, 6));
        Assert.Equal("—", Cell(13, 5));
        Assert.Equal("—", Cell(13, 6));
        Assert.Equal("缺 3 项价格", Cell(13, 9));
        Assert.Equal("—", Cell(13, 10));
        screen.Click("补齐历史价格");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["SPY", "ABC", "O:ABC260116P00040000", "XYZ"], asked.OrderBy(t => t != "SPY").ThenBy(t => t));
        Assert.NotEqual("—", Cell(13, 5));
        Assert.NotEqual("—", Cell(13, 6));
        Assert.NotEqual("—", Cell(13, 10));
        Assert.NotEqual("—", Cell(1, 10));
        Assert.Equal("2026 全年   ›", Cell(1, 0));
    }

    [AvaloniaFact]
    public void EmptyAccountOffersImportAndManualEntry()
    {
        using var screen = new Screen(true);
        Assert.False(screen.Find<StackPanel>("Pager").IsVisible);
        var actions = screen.Table.GetLogicalDescendants().OfType<Button>().Select(b => b.Content);
        Assert.Contains("导入交易", actions);
        Assert.Contains("＋ 记一笔", actions);
    }

    [AvaloniaFact]
    public void ExpiredContractShowsOnlyItsOwnTradesAndAlignedColumns()
    {
        using var screen = new Screen();
        screen.Window.RequestedThemeVariant = ThemeVariant.Light;
        screen.CheckRows(2);
        screen.Click("清仓与到期");
        screen.CheckRows(1);
        screen.Click(Contract);
        screen.Window.RequestedThemeVariant = ThemeVariant.Dark;
        screen.CheckRows(2);
        Assert.Contains(screen.All<Button>(),
            b => b.Content is string text && text.Contains("证券 / 合约") && text.Contains(Contract));

        double[] Columns(int index)
        {
            return
            [
                .. ((Grid)((Border)screen.Table.Children[index]).Child!).Children
                .Select(c => c.Bounds.X)
            ];
        }

        Assert.Equal(Columns(0), Columns(1));
        screen.Click("← 返回清仓与到期");
        screen.CheckRows(1);
    }

    [AvaloniaFact]
    public void SummaryCardsOpenBreakdownsGroupedBySymbol()
    {
        using var screen = new Screen();
        foreach (var (title, count) in new[] { ("已实现交易盈亏", 1), ("税后股息及其他", 2) })
        {
            var card = screen.All<Button>().Single(b => b.GetLogicalDescendants().OfType<TextBlock>()
                .Any(t => t.Text == title + "   ›"));
            card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = Assert.Single(screen.Window.OwnedWindows);
            Assert.Equal(title + "明细", dialog.Title);
            Assert.Equal(count, dialog.GetLogicalDescendants().OfType<Expander>().Count());
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void PagingPreservesTotalAndFiltersResetPage()
    {
        using var screen = new Screen();
        screen.Click("交易流水");
        Assert.False(screen.Find<Button>("BackButton").IsVisible);
        screen.CheckRows(25);
        screen.Click("末页");
        screen.CheckRows(3);
        Assert.Contains("172.90", screen.Summary);
        var type = screen.Find<ComboBox>("ActivityFilter");
        type.SelectedItem = "分红";
        screen.CheckRows(2);
        Assert.Contains("1.50", screen.Summary);
        type.SelectedItem = "股息扣税";
        screen.CheckRows(1);
        type.SelectedItem = "再投资买入";
        screen.CheckRows(1);
        type.SelectedItem = "分红及扣税";
        screen.CheckRows(3);
        Assert.Contains("1.40", screen.Summary);
    }

    [AvaloniaFact]
    public void ReinvestedDividendAndTaxShowAsOneRowUntilToggledOff()
    {
        using var ledger = new TempLedger();
        using var store = TestServices.OpenStore(ledger.FileName);
        var day = new DateOnly(2026, 1, 5);
        store.Save([
            new Trade(day, "Reinvest Dividend", "ABC", 0, 0, 1000, "", "CSV"),
            new Trade(day, "NRA Tax Adj", "ABC", 0, 0, -100, "", "CSV")
        ]);
        var window = TestServices.CreateWindow(store);
        window.Show();
        try
        {
            var all = window.GetLogicalDescendants().OfType<Control>().ToList();
            all.OfType<Button>().Single(b => Equals(b.Content, "交易流水"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var table = all.OfType<StackPanel>().Single(c => c.Name == "LedgerTable");
            var summary = all.OfType<TextBlock>().Single(c => c.Name == "ResultCount");

            string[] Cells(int row)
            {
                return
                [
                    .. ((Grid)((Border)table.Children[row]).Child!).Children
                    .Select(c => ((Border)c).Child is TextBlock text ? text.Text! : "")
                ];
            }

            Assert.Equal(2, table.Children.Count);
            Assert.Equal("手续费/税费", Cells(0)[5]);
            Assert.Equal("1.00", Cells(1)[5]);
            Assert.Equal("9.00", Cells(1)[6]);
            Assert.Contains("手续费/税费合计  1.00", summary.Text);

            var type = all.OfType<ComboBox>().Single(c => c.Name == "ActivityFilter");
            type.SelectedItem = "分红";
            Assert.Equal("9.00", Cells(1)[6]);
            type.SelectedItem = "股息扣税";
            Assert.Equal("-1.00", Cells(1)[6]);
            type.SelectedIndex = 0;

            all.OfType<ToggleButton>().Single(c => c.Name == "MergeDividends").IsChecked = false;
            Assert.Equal(3, table.Children.Count);
            Assert.Equal("手续费", Cells(0)[5]);
            Assert.Contains("净额合计  9.00", summary.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MonthlyAndAnnualLinksOpenExpandableDetailsInPlace()
    {
        using var screen = new Screen();
        screen.Click("月度汇总");
        screen.CheckRows(13);
        var scroll = screen.Find<ScrollViewer>("TableScroll");
        scroll.Offset = new Vector(0, 100);
        var saved = scroll.Offset;
        foreach (var period in new[] { "2026-02", "2026 全年" })
        {
            screen.Click(period + "   ›");
            var dialog = Assert.Single(screen.Window.OwnedWindows);
            Assert.Equal(period + "明细", dialog.Title);
            var items = dialog.GetLogicalDescendants().OfType<Button>().Where(b => b.Tag is string).ToList();
            Assert.Equal(8, items.Count);

            // 依次点开每一项，收集右侧明细里的文字；流水行把四列拼成一行。
            var lines = new List<string>();
            foreach (var item in items)
            {
                item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var panel = dialog.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "PeriodLines");
                Assert.NotEmpty(panel.Children);
                lines.AddRange(panel.Children.Select(line => string.Join("  ",
                    line.GetLogicalDescendants().Prepend(line).OfType<TextBlock>().Select(t => t.Text))));
            }

            Assert.Contains(lines, t => t.Contains(Contract) && t.Contains("分摊成本"));
            Assert.Contains(lines, t => t.Contains("XYZ") && t.Contains("现金股息"));
            Assert.Contains(lines, t => t.Contains("XYZ") && t.Contains("预扣税"));
            Assert.Equal(period == "2026 全年", lines.Any(t => t.Contains("再投资股息")));
            dialog.Close();
        }

        screen.CheckRows(13);
        Assert.Equal(saved, scroll.Offset);
    }

    [AvaloniaFact]
    public void PeriodUnrealizedChangesSortByAmountAndReturn()
    {
        // ABC 浮盈 31.50、收益率 300%；XYZ 浮盈 40、收益率 200%。
        using var screen = new Screen(prices: new Dictionary<string, decimal> { ["ABC"] = 40, ["XYZ"] = 30 });
        screen.Click("月度汇总");
        screen.Click("2026 全年   ›");
        var dialog = Assert.Single(screen.Window.OwnedWindows);

        void Press(Func<Button, bool> match) =>
            dialog.GetLogicalDescendants().OfType<Button>().Single(match)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        string[] Symbols()
        {
            var panel = dialog.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "PeriodLines");
            return [.. panel.Children.Skip(1).Select(line => line.GetLogicalDescendants().OfType<TextBlock>().First().Text!)];
        }

        Press(b => Equals(b.Tag, "未实现盈亏变动"));
        Assert.Equal(["XYZ", "ABC"], Symbols());
        Press(b => b.Name == "SortPeriodChange");
        Assert.Equal(["ABC", "XYZ"], Symbols());
        Press(b => b.Name == "SortPeriodRate");
        Assert.Equal(["ABC", "XYZ"], Symbols());
        Press(b => b.Name == "SortPeriodRate");
        Assert.Equal(["XYZ", "ABC"], Symbols());
        dialog.Close();
    }

    [AvaloniaFact]
    public void PeriodIncomeAndClosingsAreGroupedBySymbol()
    {
        using var screen = new Screen();
        screen.Click("月度汇总");
        screen.Click("2026 全年   ›");
        var dialog = Assert.Single(screen.Window.OwnedWindows);
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, "股息及其他"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var groups = dialog.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == "SymbolGroup").ToList();

        string[] Texts(Button button) =>
            [.. ((Grid)button.Content!).Children.Select(c => ((TextBlock)c).Text!)];

        // XYZ 股息 1.00 扣税 0.10；ABC 再投资股息 0.50。
        Assert.Equal(["▸  XYZ", "2 笔", "+0.90"], Texts(groups[0]));
        Assert.Equal(["▸  ABC", "1 笔", "+0.50"], Texts(groups[1]));
        var lines = (StackPanel)((StackPanel)groups[0].Parent!).Children[1];
        Assert.False(lines.IsVisible);
        groups[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(lines.IsVisible);
        Assert.Equal("▾  XYZ", Texts(groups[0])[0]);

        // 已实现盈亏只有到期的期权，开仓收入 2.00。
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, "已实现交易盈亏"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var closing = dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "SymbolGroup");
        Assert.Equal(["▸  " + Contract, "1 笔", "+2.00"], Texts(closing));
        dialog.Close();
    }

    [AvaloniaFact]
    public void PeriodQuantityChangesListOpeningAndClosingQuantities()
    {
        using var screen = new Screen();
        screen.Click("月度汇总");
        screen.Click("2026 全年   ›");
        var dialog = Assert.Single(screen.Window.OwnedWindows);
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, "持仓数量变化"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var panel = dialog.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "PeriodLines");
        var rows = panel.Children.Skip(1)
            .Select(line => line.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text!).ToArray())
            .ToList();

        // 年初空仓；ABC 买入 1 股，再投资 0.05 股。
        Assert.Equal(2, rows.Count);
        Assert.Equal(["ABC", "0", "1.05", "+1.05"], rows[0]);
        Assert.Equal(["XYZ", "0", "2", "+2"], rows[1]);
        dialog.Close();
    }

    [AvaloniaFact]
    public void PeriodEndValueListsCashAndSharesAndSorts()
    {
        // ABC 1.05 股市值 42，XYZ 2 股市值 60，现金 172.90，估值 274.90。
        using var screen = new Screen(prices: new Dictionary<string, decimal> { ["ABC"] = 40, ["XYZ"] = 30 });
        screen.Click("月度汇总");
        screen.Click("2026 全年   ›");
        var dialog = Assert.Single(screen.Window.OwnedWindows);

        void Press(Func<Button, bool> match) =>
            dialog.GetLogicalDescendants().OfType<Button>().Single(match)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        List<string[]> Rows()
        {
            var panel = dialog.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "PeriodLines");
            // 前两行是饼图和表头。
            return [.. panel.Children.Skip(2)
                .Select(line => line.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text!).ToArray())];
        }

        string Share(decimal amount) => (amount / 274.90m).ToString("P2");

        Press(b => Equals(b.Tag, "期末估值"));
        var rows = Rows();
        Assert.Equal(["持仓合计", "", "102.00", Share(102)], rows[0]);
        Assert.Equal(["现金", "", "172.90", Share(172.90m)], rows[1]);
        Assert.Equal(["XYZ", "2", "60.00", Share(60)], rows[2]);
        Assert.Equal(["ABC", "1.05", "42.00", Share(42)], rows[3]);
        Assert.Single(dialog.GetLogicalDescendants().OfType<DockPanel>(), p => p.Name == "AllocationChart");
        Press(b => b.Name == "SortValueAmount");
        Assert.Equal("ABC", Rows()[2][0]);
        Press(b => b.Name == "SortValueShare");
        Assert.Equal("XYZ", Rows()[2][0]);
        Press(b => b.Name == "SortValueShare");
        Assert.Equal("ABC", Rows()[2][0]);
        dialog.Close();
    }

    [AvaloniaFact]
    public void HoldingsReturnRestoresCategoryAndSearch()
    {
        using var screen = new Screen();
        screen.Click("股票  1");
        screen.CheckRows(1);
        screen.Click("基金  1");
        screen.CheckRows(2);
        screen.Click("✓ 股票  1");
        var search = screen.All<TextBox>().Single();
        search.Text = "XY";
        screen.Click("XYZ");
        screen.Find<ComboBox>("ActivityFilter").SelectedItem = "分红及扣税";
        screen.CheckRows(2);
        Assert.Contains("0.90", screen.Summary);
        screen.Click("← 返回当前持仓");
        screen.CheckRows(1);
        Assert.Equal("XY", search.Text);
        Assert.Contains(screen.All<Button>(), b => Equals(b.Content, "✓ 基金  1"));
    }
}
