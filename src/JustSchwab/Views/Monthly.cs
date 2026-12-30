using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>
/// 月度汇总页：按月和自然年列出收支、期末估值和收益率，以及补齐、录入历史价格。
/// </summary>
internal partial class MainWindow
{
    /// <summary>Massive 免费套餐每分钟 5 次请求。</summary>
    private static readonly TimeSpan RequestGap = TimeSpan.FromSeconds(12.5);

    /// <summary>取某个代码一段时间的日收盘价；测试时换成假数据。null 表示用 Massive。</summary>
    private readonly Func<string, DateOnly, DateOnly, Task<Dictionary<DateOnly, decimal>>>? _history;

    private Dictionary<(string, DateOnly), decimal> _closes = new();
    private Button? _fill;
    private readonly TextBlock _fillStatus = Label("", 12);

    /// <summary>
    /// 某个月末的取价函数，数据来自内存里的报价和历史收盘价。
    /// </summary>
    /// <param name="month">要估值的月份。</param>
    /// <returns>按代码取价的函数。</returns>
    private Func<string, decimal?> PriceAt(MonthBook month) => Valuation.PriceAt(month, _prices, _closes);

    /// <summary>
    /// “补齐历史价格”按钮，只创建一次。
    /// </summary>
    /// <returns>按钮控件。</returns>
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

    /// <summary>
    /// 响应“补齐历史价格”：准备查询，显示进度和结果。查询和保存在 HistoryFill 里。
    /// </summary>
    private async Task FillHistory()
    {
        var wanted = HistoryFill.FindMissing(_rows, _today(), PriceAt);
        var queries = wanted.Where(w => w.Ticker != null).ToList();
        if (queries.Count == 0)
        {
            Log.Info($"补齐历史价格：没有可自动查询的代码，{wanted.Count} 个代码需要手填");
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
        try
        {
            _fillStatus.Text = "正在查询交易日…";
            // 测试用的假数据不需要限速。
            var result = await HistoryFill.Run(
                _db, queries, fetch, _history == null ? RequestGap : TimeSpan.Zero,
                () => _closed,
                (code, number) => _fillStatus.Text = $"正在查询 {code}（{number}/{queries.Count}）"
            );
            if (_closed)
            {
                return;
            }

            Reload();
            ShowFillResult(result);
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

    /// <summary>
    /// 显示补齐结果和还缺的价格个数。
    /// </summary>
    /// <param name="result">补齐的结果。</param>
    private void ShowFillResult(FillResult result)
    {
        var left = Valuation.Months(_rows, _today()).Where(m => !m.Current).Sum(m => m.Missing(PriceAt(m)).Count);
        Log.Info($"历史价格还缺 {left} 个");
        _fillStatus.Text = $"补齐 {result.Filled} 个价格"
                           + (left > 0 ? $"，还缺 {left} 个，点“月末估值”列手填" : "")
                           + (result.Failed.Count > 0 ? $"；{result.Failed.Count} 个代码查询失败" : "");
        ToolTip.SetTip(_fillStatus, result.Failed.Count > 0 ? string.Join("\n", result.Failed) : null);
    }

    /// <summary>
    /// 查看、录入或修改某个月末的持仓价格。清空输入框会删除已保存的价格。
    /// </summary>
    /// <param name="month">要录入价格的月份。</param>
    /// <returns>弹窗关闭时完成的任务。</returns>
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
            var changes = new List<(string, DateOnly, decimal?)>();
            var savedPrice = PriceAt(month);
            foreach (var (code, box) in inputs)
            {
                decimal? price = string.IsNullOrWhiteSpace(box.Text) ? null : Trade.Number(box.Text);
                if (price != savedPrice(code))
                {
                    changes.Add((code, month.End, price));
                }
            }

            _db.SaveCloses(changes, "手记");
            Reload();
        });
    }

    /// <summary>
    /// 把 MonthlyReport 算出的数字变成表格单元格。
    /// </summary>
    /// <returns>每行的单元格，文字或控件。</returns>
    private List<object[]> MonthlyRows()
    {
        var table = new List<object[]>();
        foreach (var row in MonthlyReport.Build(_rows, _today(), PriceAt))
        {
            Control name;
            object valueCell;
            if (row.IsYear)
            {
                var title = Label($"{row.Month.End.Year} 全年");
                title.FontWeight = FontWeight.Bold;
                name = title;
                valueCell = F(row.Value);
            }
            else
            {
                name = MonthLink(row.Month);
                valueCell = EstimateCell(row.Month, row.Value);
            }

            table.Add(
            [
                name, F(row.NetDeposit), F(row.Realized), F(row.Income), F(row.Realized + row.Income), F(row.Cash),
                F(row.Fees), valueCell, row.Rate?.ToString("P2") ?? "—"
            ]);
        }

        return table;
    }

    /// <summary>
    /// 跳到交易流水页并按月份过滤的链接。
    /// </summary>
    /// <param name="month">链接对应的月份。</param>
    /// <returns>按钮控件。</returns>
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

    /// <summary>
    /// “月末估值”单元格。过去的月份可以点开录入价格；本月用当前报价，在持仓页修改。
    /// </summary>
    /// <param name="month">单元格对应的月份。</param>
    /// <param name="value">月末估值。</param>
    /// <returns>文字或按钮。</returns>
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
