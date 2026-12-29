using JustSchwab.Models;
using JustSchwab.Services;
using Xunit;

namespace JustSchwab.Tests;

public class ReturnsTests
{
    private static readonly DateOnly Today = new(2026, 1, 1);

    private static Trade Transfer(int daysAgo, long cents)
    {
        return new Trade(Today.AddDays(-daysAgo), "Wire Received", "", 0, 0, cents, "", "CSV");
    }

    [Theory]
    [InlineData(110, .1)]
    [InlineData(80, -.2)]
    [InlineData(100, 0)]
    public void OneDepositHeldForAYear(int value, double expected)
    {
        Assert.Equal(expected, Returns.Annualized([Transfer(365, 10000)], value, Today)!.Value, 8);
    }

    [Fact]
    public void LaterDepositsAndWithdrawalsAreWeightedByTime()
    {
        // 100 * 1.1^2 + 100 * 1.1 - 50 = 181
        var rate = Returns.Annualized([Transfer(730, 10000), Transfer(365, 10000), Transfer(0, -5000)], 181, Today);
        Assert.Equal(.1, rate!.Value, 8);
    }

    [Fact]
    public void ShortOrMissingHistoryHasNoRate()
    {
        Assert.Null(Returns.Annualized([], 100, Today));
        Assert.Null(Returns.Annualized([Transfer(Returns.MinimumDays - 1, 10000)], 110, Today));
    }
}
