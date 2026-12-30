using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.ViewModels;
using Xunit;

namespace JustSchwab.Tests;

public class LedgerTests
{
    private static Trade Entry(string action, decimal quantity, long cents, string symbol = "EXAMPLE")
    {
        return new Trade(new DateOnly(2026, 1, 5), action, symbol, quantity, 0, cents, "", "CSV");
    }

    [Fact]
    public void PartialSaleKeepsMovingAverage()
    {
        var book = new Book([Entry("Buy", 100, -100000), Entry("Buy", 100, -200000), Entry("Sell", 50, 90000)]);
        var position = book.Assets["EXAMPLE"];
        Assert.Equal(150m, position.Quantity);
        Assert.Equal(15m, position.Basis / position.Quantity);
        Assert.Equal(150m, book.RealizedGain);
        Assert.Equal(book.RealizedGain, Assert.Single(book.Closings).Gain);
    }

    [Fact]
    public void ReinvestmentDoesNotDoubleCountIncome()
    {
        var book = new Book([
            Entry("Reinvest Dividend", 0, 1000), Entry("NRA Tax Adj", 0, -100),
            Entry("Reinvest Shares", 0.125m, -900)
        ]);
        Assert.Equal(9m, book.Income);
        Assert.Equal(0m, book.Cash);
        Assert.Equal(9m, book.Assets["EXAMPLE"].Basis);
    }

    [Fact]
    public void ExpiryRealizesShortPremium()
    {
        const string OptionContract = "XYZ 01/16/2026 40.00 P";
        var book = new Book([Entry("Sell to Open", 1, 1299, OptionContract), Entry("Expired", 1, 0, OptionContract)]);
        Assert.Equal(12.99m, book.RealizedGain);
        Assert.Equal(0m, book.Assets[OptionContract].Quantity);
    }

    [Fact]
    public void ImportCountsIdenticalTrades()
    {
        var first = Entry("Buy", 1, -999);
        Assert.Single(TradeMatcher.FindNewTrades([first], [first, first]));
        Assert.Empty(TradeMatcher.FindNewTrades([first, first], [first, first]));
    }

    [Fact]
    public void TreasuryQuotesUseHundredDollarUnits()
    {
        var book = new Book([Entry("Buy", 1000, -99000, "912ABC123")]);
        Assert.Equal(10m, book.Assets["912ABC123"].Units);
    }

    [Fact]
    public void DividendFilterSeparatesPurchasesAndTax()
    {
        Assert.True(ActivityFilter.Matches("分红及扣税", "NRA Tax Adj"));
        Assert.False(ActivityFilter.Matches("分红", "NRA Tax Adj"));
        Assert.False(ActivityFilter.Matches("分红", "Reinvest Shares"));
    }
}
