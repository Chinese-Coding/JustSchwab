using System.Globalization;
using System.Text.Json;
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
        Assert.Equal(DateOnly.Parse(day, CultureInfo.InvariantCulture), Market.EasternDate(at));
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

        Assert.Equal(21.75m, Market.Parse(Response("USD", 1), "ABC").Price);
        Assert.Throws<InvalidDataException>(() => Market.Parse(Response("USD", 1), "XYZ"));
        Assert.Throws<InvalidDataException>(() => Market.Parse(Response("EUR", 1), "ABC"));
        Assert.Throws<InvalidDataException>(() => Market.Parse(Response("USD", 6), "ABC"));
    }
}
