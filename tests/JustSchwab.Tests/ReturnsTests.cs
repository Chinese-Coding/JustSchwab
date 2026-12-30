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
        Assert.Equal(expected, Returns.CalculateAnnualizedReturn([Transfer(365, 10000)], value, Today)!.Value, 8);
    }

    [Fact]
    public void LaterDepositsAndWithdrawalsAreWeightedByTime()
    {
        // 100 * 1.1^2 + 100 * 1.1 - 50 = 181
        var rate = Returns.CalculateAnnualizedReturn([Transfer(730, 10000), Transfer(365, 10000), Transfer(0, -5000)], 181, Today);
        Assert.Equal(.1, rate!.Value, 8);
    }

    [Fact]
    public void PeriodReturnIsNotAnnualized()
    {
        var start = new DateOnly(2026, 1, 31);
        var end = new DateOnly(2026, 2, 28);
        Assert.Equal(.05, Returns.CalculatePeriodReturn([], 100, 105, start, end)!.Value, 8);
        // 期末当天的入金不带来收益。
        var late = new Trade(end, "Wire Received", "", 0, 0, 5000, "", "CSV");
        Assert.Equal(.05, Returns.CalculatePeriodReturn([late], 100, 155, start, end)!.Value, 8);
    }

    [Fact]
    public void FirstPeriodStartsAtFirstDeposit()
    {
        var deposit = new Trade(new DateOnly(2026, 4, 15), "Wire Received", "", 0, 0, 10000, "", "CSV");
        var rate = Returns.CalculatePeriodReturn([deposit], 0, 105, new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30));
        Assert.Equal(.05, rate!.Value, 8);
        Assert.Null(Returns.CalculatePeriodReturn([], 0, 0, new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30)));
    }

    [Fact]
    public void ShortOrMissingHistoryHasNoRate()
    {
        Assert.Null(Returns.CalculateAnnualizedReturn([], 100, Today));
        Assert.Null(Returns.CalculateAnnualizedReturn([Transfer(Returns.MinimumDays - 1, 10000)], 110, Today));
    }
}
