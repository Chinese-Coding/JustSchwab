using System.Globalization;
using System.Text.Json;
using JustSchwab.Models;
using JustSchwab.Services;
using Xunit;

namespace JustSchwab.Tests;

public class MarketTests
{
    [Theory]
    [InlineData("2026-12-26T02:00:00Z", "2026-12-25")] // 冬令时，新加坡周六 10:00
    [InlineData("2026-12-26T05:00:00Z", "2026-12-26")]
    [InlineData("2026-07-11T03:59:00Z", "2026-07-10")] // 夏令时
    [InlineData("2026-07-11T04:00:00Z", "2026-07-11")]
    public void TradingDayFollowsUsEasternDate(string instant, string day)
    {
        var at = DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture);
        Assert.Equal(DateOnly.Parse(day, CultureInfo.InvariantCulture), Market.GetEasternDate(at));
    }

    [Fact]
    public void QuoteRequiresMatchingSymbolCurrencyAndFreshTimestamp()
    {
        static string Response(string currency, int daysAgo)
        {
            var meta = new
            {
                currency,
                symbol = "ABC",
                regularMarketTime = DateTimeOffset.UtcNow.AddDays(-daysAgo).ToUnixTimeSeconds(),
                regularMarketPrice = 21.75m
            };
            return JsonSerializer.Serialize(new { chart = new { result = new[] { new { meta } } } });
        }

        Assert.Equal(21.75m, Market.ParseQuote(Response("USD", 1), "ABC").Price);
        Assert.Throws<InvalidDataException>(() => Market.ParseQuote(Response("USD", 1), "XYZ"));
        Assert.Throws<InvalidDataException>(() => Market.ParseQuote(Response("EUR", 1), "ABC"));
        Assert.Throws<InvalidDataException>(() => Market.ParseQuote(Response("USD", 6), "ABC"));
    }

    [Theory]
    [InlineData("ABC", "ABC")]
    [InlineData("BRKB", "BRK.B")]
    [InlineData("ABC 01/16/2026 40.00 P", "O:ABC260116P00040000")]
    [InlineData("912797AB1", null)]
    public void MassiveTickerCoversExpiredOptions(string code, string? expected)
    {
        Assert.Equal(expected, Market.GetTickerSymbol(new Position(code).Kind, code, true));
    }

    [Fact]
    public void ParsesDailyBarsByEasternDate()
    {
        // 2026-04-30 00:00 美东时间。
        var bars = Market.ParseBars("""{"results":[{"t":1777521600000,"c":271.35}]}""");
        Assert.Equal(271.35m, bars[new DateOnly(2026, 4, 30)]);
        Assert.Empty(Market.ParseBars("""{"resultsCount":0}"""));
    }
}
