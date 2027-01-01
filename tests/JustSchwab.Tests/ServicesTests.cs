using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.Utilities;
using Xunit;

namespace JustSchwab.Tests;

public class ServicesTests
{
    private static readonly DateOnly Day = new(2026, 1, 5);

    private static ManualTradeInput Input(string action, string code = "SCHD", string quantity = "10", string price = "20",
        string fee = "1", string cash = "")
    {
        return new ManualTradeInput("2026-01-05", action, code, quantity, price, fee, cash, "");
    }

    [Fact]
    public void MoneyConversionRoundsHalfCentsAwayFromZero()
    {
        Assert.Equal(101L, MoneyConverter.ConvertDollarsToCents(1.005m));
        Assert.Equal(-101L, MoneyConverter.ConvertDollarsToCents(-1.005m));
        Assert.Equal(-1.01m, MoneyConverter.ConvertCentsToDollars(-101));
    }

    [Fact]
    public void ImportNormalizesSymbolsAndPreservesMissingFees()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
        try
        {
            File.WriteAllText(path, """
                {"BrokerageTransactions":[
                    {"Date":"1/5/2026","Action":"Buy","Symbol":" abc   1/16/2026  50 c ",
                     "Quantity":"1","Price":"10","Amount":"($1,000.00)"}
                ]}
                """);
            var trade = Assert.Single(TradeImporter.ReadFromFile(path));
            Assert.Equal("ABC 1/16/2026 50 C", trade.Symbol);
            Assert.Equal(-100000L, trade.NetAmountInCents);
            Assert.Null(trade.FeeInCents);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FeeMatchingPreservesDuplicateOrderAndExistingFees()
    {
        var first = ManualTradeFactory.Create(Input("Buy")) with { Id = 1 };
        var second = first with { Id = 2, FeeInCents = null };
        var incoming = new[] { first with { FeeInCents = 5 }, first with { FeeInCents = 0 } };

        var update = Assert.Single(TradeMatcher.FindFeeUpdates([first, second], incoming));
        Assert.Equal(second with { FeeInCents = 0 }, update);
        Assert.Null(second.FeeInCents);
    }

    [Theory]
    [InlineData("Buy", -20100)]
    [InlineData("Sell", 19900)]
    public void ManualTradeComputesCashIncludingFee(string action, long cents)
    {
        var trade = ManualTradeFactory.Create(Input(action));

        Assert.Equal(cents, trade.NetAmountInCents);
        Assert.Equal(100, trade.FeeInCents);
    }

    [Fact]
    public void ManualOptionActionRequiresFullContract()
    {
        Assert.Throws<Exception>(() => ManualTradeFactory.Create(Input("Sell to Open")));
    }

    [Fact]
    public void InvalidNumberMessageDoesNotEchoTheInput()
    {
        var error = Assert.Throws<FormatException>(() => NumberParser.Parse("12x34"));

        Assert.DoesNotContain("12x34", error.Message);
    }

    [Fact]
    public void MergedLineCountsTaxAsFee()
    {
        var dividend = new Trade(Day, "Reinvest Dividend", "SCHD", 0, 0, 1000, "", "CSV");
        var tax = new Trade(Day, "NRA Tax Adj", "SCHD", 0, 0, -100, "", "CSV");

        var summary = LedgerReport.Filter([[dividend, tax]], t => t.Action == "NRA Tax Adj");

        Assert.Equal(2, summary.Count);
        Assert.Equal(9m, summary.Cash);
        Assert.Equal(1m, summary.Fees);
        Assert.Equal(0, summary.UnknownFees);
    }

    [Fact]
    public void HoldingSharesUseOnlyPricedPositions()
    {
        var book = new Book(
        [
            new Trade(Day, "Buy", "AAA", 1, 10, -1000, "", "CSV"),
            new Trade(Day, "Buy", "BBB", 3, 10, -3000, "", "CSV"),
            new Trade(Day, "Buy", "CCC", 1, 10, -1000, "", "CSV")
        ]);

        var rows = Portfolio.GetHoldings(book, new Dictionary<string, decimal> { ["AAA"] = 10, ["BBB"] = 10 })
            .ToDictionary(r => r.Position.Symbol);

        Assert.Equal(.25m, rows["AAA"].Share);
        Assert.Equal(.75m, rows["BBB"].Share);
        Assert.Null(rows["CCC"].Share);
    }
}
