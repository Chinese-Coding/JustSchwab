using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.ViewModels;
using Xunit;

namespace JustSchwab.Tests;

/// <summary>验证界面共用的账本、流水和报价计算口径。</summary>
public class ReportTests
{
    private static readonly DateOnly Day = new(2026, 1, 5);

    /// <summary>构造以美分为净额的测试交易。</summary>
    private static Trade Row(string action, long cents, decimal quantity = 0, string code = "ABC") =>
        new(Day, action, code, quantity, 0, cents, "", "CSV");

    [Fact]
    public void AllocationSlicesSkipNegativesAndMergeSmallHoldings()
    {
        // 10 个多头市值 10 到 100，一个空头，现金 5。
        var holdings = new List<HoldingRow>();
        for (var i = 1; i <= 10; i++)
        {
            holdings.Add(new HoldingRow(new Position($"S{i:00}"), 1, i * 10, null));
        }

        holdings.Add(new HoldingRow(new Position("SHORT"), 1, -50, null));

        var slices = Valuation.BuildAllocationSlices(5, holdings);

        Assert.Equal(Valuation.MaxAllocationSlices, slices.Count);
        Assert.Equal("S10", slices[0].Name);
        Assert.Equal("现金", slices[^2].Name);
        Assert.Equal("其他", slices[^1].Name);
        // S01 到 S04 合并。
        Assert.Equal(100, slices[^1].Value);
        Assert.Equal(555, slices.Sum(slice => slice.Value));
        Assert.DoesNotContain(slices, slice => slice.Name == "SHORT");
        Assert.Empty(Valuation.BuildAllocationSlices(-1, []));
    }

    [Fact]
    public void MonthlyProfitOffsetsPriorGainsOnSaleAndExcludesDeposits()
    {
        var february = Day.AddMonths(1);
        Trade[] trades = [
            Row("Wire Received", 10000), Row("Buy", -1000, 1),
            Row("Wire Received", 5000) with { TradeDate = february },
            Row("Cash Dividend", 100) with { TradeDate = february },
            Row("Sell", 1300, 1) with { TradeDate = february }
        ];
        var rows = MonthlyReport.Build(trades, february, _ => _ => 12m);
        Assert.Equal(2m, rows[2].UnrealizedChange);
        Assert.Equal(2m, rows[2].TotalProfit);
        Assert.Equal(4m, rows[1].RealizedTotal);
        Assert.Equal(-2m, rows[1].UnrealizedChange);
        Assert.Equal(2m, rows[1].TotalProfit);
        Assert.Equal(0m, rows[0].UnrealizedChange);
        Assert.Equal(4m, rows[0].TotalProfit);

        var details = MonthlyReport.BuildDetails(rows[1], _ => _ => 12m);
        Assert.Equal(50m, Assert.Single(details.Transfers).NetAmountInDollars);
        Assert.Equal(3m, Assert.Single(details.Closings).Gain);
        Assert.Equal(1m, Assert.Single(details.Distributions).NetAmountInDollars);
        var sold = Assert.Single(details.Holdings);
        Assert.Null(sold.Closing);
        Assert.Equal(-2m, sold.Change);

        var missing = MonthlyReport.Build(trades, february, _ => _ => null);
        Assert.Null(missing[1].UnrealizedChange);
        Assert.Null(missing[1].TotalProfit);
        Assert.Equal(4m, missing[0].TotalProfit);
    }

    /// <summary>无流水月份也显示持仓，全年变动从上年末算起，缺价保留未知。</summary>
    [Fact]
    public void PeriodHoldingsUseOpeningAndClosingQuotes()
    {
        Trade[] trades = [
            Row("Buy", -1000, 1) with { TradeDate = Day.AddMonths(-1) },
            Row("Cash Dividend", 25)
        ];
        Func<string, decimal?> Prices(MonthBook month) => _ => month.End.Month switch
        {
            12 => 12m,
            1 => 9m,
            2 => 8m,
            _ => null
        };

        var rows = MonthlyReport.Build(trades, Day.AddMonths(2), Prices);
        var february = MonthlyReport.BuildDetails(rows[2], Prices);
        Assert.Empty(february.Distributions);
        var holding = Assert.Single(february.Holdings);
        Assert.Equal(-1m, holding.Change);
        Assert.Equal(-2m, holding.Closing!.Floating);
        Assert.Equal(-0.2m, holding.Closing.Return);
        var annual = MonthlyReport.BuildDetails(rows[0], Prices);
        Assert.Single(annual.Distributions);
        var missing = Assert.Single(annual.Holdings);
        Assert.Equal(2m, missing.Opening!.Floating);
        Assert.Null(missing.Change);
        Assert.Null(missing.Closing!.Return);
    }

    /// <summary>预录下月交易时，期初浮盈与本月估值都用当前报价。</summary>
    [Fact]
    public void FuturePeriodKeepsCurrentOpeningQuote()
    {
        Trade[] trades = [
            Row("Buy", -1000, 1),
            Row("Wire Received", 500) with { TradeDate = Day.AddMonths(1) }
        ];
        Func<string, decimal?> Prices(MonthBook month) => _ => month.IsCurrent ? 12m : null;
        var rows = MonthlyReport.Build(trades, Day, Prices);
        var details = MonthlyReport.BuildDetails(rows[1], Prices);
        Assert.Equal(0m, Assert.Single(details.Holdings).Change);
        Assert.Equal(0m, rows[1].UnrealizedChange);
    }

    /// <summary>平仓收益抵减回本价，账户盈亏扣除净入金。</summary>
    [Fact]
    public void PartialSaleReducesBreakEvenPrice()
    {
        var book = new Book([Row("Wire Received", 10000), Row("Buy", -4000, 4), Row("Sell", 2600, 2)]);
        var prices = new Dictionary<string, decimal> { ["ABC"] = 12 };
        var holding = Assert.Single(Portfolio.GetHoldings(book, prices));
        Assert.Equal(10m, holding.AveragePrice);
        Assert.Equal(7m, holding.BreakEvenPrice);
        Assert.Equal(6m, Assert.Single(BreakdownReport.GroupClosings(book)).Total);
        var summary = Portfolio.BuildSummary(book, prices, Day);
        Assert.Equal(110m, summary.Value);
        Assert.Equal(10m, summary.Profit);
        Assert.Equal(holding.Total, summary.Profit);
    }

    /// <summary>缺价时仍能看成本，估值与收益保持未知。</summary>
    [Fact]
    public void MissingQuoteLeavesProfitUnknown()
    {
        var book = new Book([Row("Buy", -1000, 1)]);
        var prices = new Dictionary<string, decimal>();
        Assert.Equal(new AccountSummary(null, null, null, 1), Portfolio.BuildSummary(book, prices, Day));
        Assert.Equal(10m, Assert.Single(Portfolio.GetHoldings(book, prices)).AveragePrice);
    }

    /// <summary>流水和明细使用相同的扣税分类，其他交易保留原顺序。</summary>
    [Theory]
    [InlineData("NRA Tax Adj")]
    [InlineData("NRA Tax")]
    [InlineData("NRA Withholding")]
    [InlineData("Foreign Tax Paid")]
    public void TaxClassificationAgreesAcrossReports(string action)
    {
        var tax = Row(action, -100);
        var buy = Row("Buy", -2000, 1);
        var dividend = Row("Reinvest Dividend", 1000);
        Trade[] trades = [tax, buy, dividend];
        var lines = DividendMerge.BuildRows(trades);
        Assert.Equal(2, lines.Count);
        Assert.Same(buy, Assert.Single(lines[0]));
        Assert.Equal([dividend, tax], lines[1]);
        Assert.True(ActivityFilter.Matches("股息扣税", action));
        var report = LedgerReport.Filter(lines, t => t.Action == action);
        var line = Assert.Single(report.Lines);
        Assert.Equal(9m, line.Cash);
        Assert.Equal(1m, line.Fee);
        var book = new Book(trades);
        Assert.Equal(9m, Assert.Single(BreakdownReport.GroupIncome(book)).Total);
        Assert.Equal(-1m, BreakdownReport.GroupByType(book).Single(g => g.Key == "股息扣税").Total);
    }

    /// <summary>同日还有普通股息时不能确定税款归属。</summary>
    [Fact]
    public void AmbiguousTaxStaysSeparate()
    {
        Trade[] rows = [Row("Reinvest Dividend", 500), Row("Cash Dividend", 100), Row("NRA Tax", -10)];
        var lines = DividendMerge.BuildRows(rows);
        Assert.Equal(rows, lines.Select(line => Assert.Single(line)));
    }

    /// <summary>手工编辑仅保存变化项，空白删除原值。</summary>
    [Fact]
    public void HistoryChangesSkipUnchangedPrices()
    {
        var inputs = new Dictionary<string, string?> { ["A"] = "10.00", ["B"] = " ", ["C"] = "12" };
        var changes = HistoryFill.GetPriceChanges(Day, inputs, _ => 10m);
        Assert.Equal(2, changes.Count);
        Assert.Contains(("B", Day, null), changes);
        Assert.Contains(("C", Day, 12m), changes);
    }

    /// <summary>同一持仓缺两个月的收盘价时按两项计，本月除外。</summary>
    [Fact]
    public void CountsMissingMonthsPerSymbol()
    {
        var count = HistoryFill.CountMissingPrices([Row("Buy", -1000, 1)], Day.AddMonths(2), _ => _ => null);
        Assert.Equal(2, count);
    }

    /// <summary>失败的报价及时间均不覆盖原记录。</summary>
    [Fact]
    public void FailedQuotesAreExcludedFromWrites()
    {
        var failed = new QuoteResult("B", 0, "", "超时");
        var batch = QuoteUpdate.Collect([new QuoteResult("A", 10, "time", ""), failed]);
        Assert.Equal("A", Assert.Single(batch.Prices).Key);
        Assert.Equal("time", Assert.Single(batch.Times).Value);
        Assert.Same(failed, Assert.Single(batch.Failed));
    }

    /// <summary>日志保留状态码，排除可能包含请求头和价格的原始文本。</summary>
    [Fact]
    public void FailureReasonDoesNotEchoRawMessages()
    {
        var error = new HttpRequestException("Bearer sample", null, System.Net.HttpStatusCode.Forbidden);
        Assert.Equal("HTTP 403", LoggerExtensions.GetErrorReason(error));
        Assert.Equal("FormatException", LoggerExtensions.GetErrorReason(new FormatException("123.45")));
    }
}
