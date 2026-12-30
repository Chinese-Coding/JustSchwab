using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Views;

// 月度汇总页：按月和自然年列出收支、期末估值和收益率，以及补齐、录入历史价格。
internal partial class MainWindow
{
    // Massive 免费套餐每分钟 5 次请求。
    private static readonly TimeSpan RequestGap = TimeSpan.FromSeconds(12.5);

    // 取某个代码一段时间的日收盘价；测试时换成假数据。null 表示用 Massive。
    private readonly Func<string, DateOnly, DateOnly, Task<Dictionary<DateOnly, decimal>>>? _history;

    private Dictionary<(string, DateOnly), decimal> _closes = new();
    private Button? _fill;
    private readonly TextBlock _fillStatus = Label("", 12);

    // 月末用的价格：本月用当前报价，过去的月份用历史收盘价。查不到返回 null。
    private Func<string, decimal?> PriceAt(MonthBook month) => code =>
    {
        if (month.Current)
        {
            return _prices.TryGetValue(code, out var quote) ? quote : null;
        }

        return _closes.TryGetValue((code, month.End), out var close) ? close : null;
    };

    private Button FillButton()
    {
        if (_fill != null)
        {
            return _fill;
        }

        _fill = Btn("补齐历史价格", FillHistory);
        _fill.FontSize = 12;
        ToolTip.SetTip(_fill, "从 Massive 查询过去各月末缺少的收盘价。免费套餐限速，每个代码约 13 秒。国债请手填。");
        _fillStatus.Foreground = Muted;
        return _fill;
    }

    // 只查缺少的（代码, 月末），查到一个代码就保存一个。价格必须来自当月最后一个交易日，否则留空待手填。
    private async Task FillHistory()
    {
        var wanted = Valuation.Months(_rows, _today())
            // 先挑出不是本月的的 month
            .Where(m => !m.Current)
            // 挑选出那些没有价格股票, 并将其构造成 (Position, End) 的临时元组
            .SelectMany(m => m.Missing(PriceAt(m)).Select(p => (p.kind, p.code, m.End)))
            .GroupBy(x => x.code)
            // 根据仓位的 code 进行分类, 获取到每个仓位的 code (内部表示码), ticker 查询表示码, 以及需要查询的日期
            .Select(g => (Code: g.Key, Ticker: Market.Ticker(g.First().kind, g.First().code, true),
                Ends: g.Select(x => x.End).ToList()))
            .ToList();
        // 挑选出那些可以被查询的请求
        var queries = wanted.Where(w => w.Ticker != null).ToList();
        if (queries.Count == 0)
        {
            _fillStatus.Text = wanted.Count == 0 ? "没有缺少的历史价格" : "缺少的价格需要手填";
            return;
        }

        var fetch = _history;
        if (fetch == null)
        {
            var key = Market.MassiveKey() ?? throw new Exception("缺少 MASSIVE_API_KEY：请设置环境变量");
            fetch = (ticker, from, to) => Market.History(key, ticker, from, to);
        }

        _fill!.IsEnabled = false;
        var failed = new List<string>();
        var filled = 0;
        try
        {
            var from = queries.Min(q => q.Ends.Min()).AddDays(-10);
            var to = queries.Max(q => q.Ends.Max());
            _fillStatus.Text = "正在查询交易日…";
            // SPY 每个交易日都有成交，用它确定各月最后一个交易日，不用自己维护节假日表。
            var lastDays = (await fetch("SPY", from, to)).Keys
                .GroupBy(Valuation.MonthEnd)
                .ToDictionary(g => g.Key, g => g.Max());
            for (var i = 0; i < queries.Count && !_closed; i++)
            {
                var (code, ticker, ends) = queries[i];
                if (_history == null)
                {
                    await Task.Delay(RequestGap);
                }

                if (_closed)
                {
                    break;
                }

                _fillStatus.Text = $"正在查询 {code}（{i + 1}/{queries.Count}）";
                try
                {
                    var bars = await fetch(ticker!, ends.Min().AddDays(-10), ends.Max());
                    if (_closed)
                    {
                        break;
                    }

                    var found = ends
                        .Where(end => lastDays.TryGetValue(end, out var day) && bars.ContainsKey(day))
                        .Select(end => (code, end, (decimal?)bars[lastDays[end]]))
                        .ToList();
                    _db.SaveCloses(found, "Massive");
                    filled += found.Count;
                }
                catch (Exception e)
                {
                    Log.Error("历史价格查询失败：" + code, e);
                    failed.Add(code + "  " + e.Message);
                }
            }

            if (_closed)
            {
                return;
            }

            Reload();
            var left = Valuation.Months(_rows, _today()).Where(m => !m.Current).Sum(m => m.Missing(PriceAt(m)).Count);
            _fillStatus.Text = $"补齐 {filled} 个价格"
                               + (left > 0 ? $"，还缺 {left} 个，点“月末估值”列手填" : "")
                               + (failed.Count > 0 ? $"；{failed.Count} 个代码查询失败" : "");
            ToolTip.SetTip(_fillStatus, failed.Count > 0 ? string.Join("\n", failed) : null);
        }
        catch (Exception)
        {
            _fillStatus.Text = "查询失败";
            throw;
        }
        finally
        {
            _fill.IsEnabled = true;
        }
    }

    // 查看、录入或修改某个月末的持仓价格。清空输入框会删除已保存的价格。
    private Task EnterCloses(MonthBook month)
    {
        var form = new StackPanel { Spacing = 10 };
        var inputs = new List<(string Code, TextBox Box)>();
        foreach (var p in month.Holdings.OrderBy(p => p.code))
        {
            var saved = PriceAt(month)(p.code);
            var box = new TextBox
            {
                Text = saved is { } value ? D(value) : "",
                Watermark = p.kind == "美国国债" ? "每百美元面值的价格" : "美元"
            };
            form.Children.Add(Label($"{p.code}    持仓 {D(p.qty)}", 13));
            form.Children.Add(box);
            inputs.Add((p.code, box));
        }

        return Dialog($"{month.End:yyyy-MM}  月末价格", form, "保存", () =>
        {
            // 只写改动过的项，避免把查询来的价格标成手记。
            var changes = inputs
                .Select(x => (x.Code, month.End,
                    Price: string.IsNullOrWhiteSpace(x.Box.Text) ? (decimal?)null : Trade.Number(x.Box.Text)))
                .Where(x => x.Price != PriceAt(month)(x.Code))
                .ToList();
            _db.SaveCloses(changes, "手记");
            Reload();
        });
    }

    // 表格行：每年一行合计，下面是这一年的各月，新的在前。
    private List<object[]> MonthlyRows()
    {
        var result = new List<object[]>();
        var months = Valuation.Months(_rows, _today());
        var previous = (Book: new Book([]), Value: (decimal?)0m, End: DateOnly.MinValue);
        foreach (var year in months.GroupBy(m => m.End.Year))
        {
            var opening = previous;
            var block = new List<object[]>();
            foreach (var m in year)
            {
                var value = m.Value(PriceAt(m));
                var start = previous.End == DateOnly.MinValue ? m.End.AddMonths(-1) : previous.End;
                block.Add(Row(MonthLink(m), m, previous.Book, previous.Value, start, value, EstimateCell(m, value),
                    _rows.Where(t => t.Day > start && t.Day <= m.End)));
                previous = (m.Book, value, m.End);
            }

            var last = year.Last();
            var yearStart = new DateOnly(year.Key - 1, 12, 31);
            var title = Label($"{year.Key} 全年");
            title.FontWeight = FontWeight.Bold;
            block.Add(Row(title, last, opening.Book, opening.Value, yearStart, previous.Value, F(previous.Value),
                _rows.Where(t => t.Day.Year == year.Key)));
            block.Reverse();
            result.InsertRange(0, block);
        }

        return result;

        object[] Row(Control name, MonthBook m, Book before, decimal? startValue, DateOnly start, decimal? endValue,
            object valueCell, IEnumerable<Trade> trades)
        {
            var period = trades.ToList();
            var next = m.Book;
            var end = m.Current ? _today() : m.End;
            var rate = startValue is { } a && endValue is { } b
                ? Returns.Period(next.transfers, a, b, start, end)
                : null;
            return
            [
                name, F(next.net - before.net), F(next.real - before.real), F(next.income - before.income),
                F(next.real + next.income - before.real - before.income), F(next.cash),
                // 一笔手续费记录都没有时显示“—”，避免误读为零。
                period.All(t => t.Fee == null) ? "—" : F(period.Sum(t => t.Fee ?? 0) / 100m),
                valueCell, rate?.ToString("P2") ?? "—"
            ];
        }
    }

    private Button MonthLink(MonthBook month)
    {
        var key = month.End.ToString("yyyy-MM");
        var jump = Click(key + "   ›", () => OpenLedger(period: key));
        jump.Foreground = Link;
        jump.Background = Brushes.Transparent;
        jump.Padding = new Thickness(0, 5);
        // 流水页的月份下拉框只有发生过交易的月份。
        jump.IsEnabled = _rows.Any(t => t.Day.ToString("yyyy-MM") == key);
        return jump;
    }

    // 过去月份的估值可以点开录入价格；本月用当前报价，在持仓页修改。
    private object EstimateCell(MonthBook month, decimal? value)
    {
        var missing = month.Missing(PriceAt(month)).Count;
        var text = value != null ? F(value) : missing > 0 ? $"缺 {missing} 项价格" : "—";
        if (month.Current || month.Holdings.Count == 0 || month.Book.issues.Count > 0)
        {
            return text;
        }

        var button = Btn(text, () => EnterCloses(month));
        button.FontSize = 14;
        button.Padding = new Thickness(4, 3);
        button.Background = Brushes.Transparent;
        button.Foreground = value == null ? Link : Ink;
        ToolTip.SetTip(button, "查看或录入月末价格");
        return button;
    }
}
