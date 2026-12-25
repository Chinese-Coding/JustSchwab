using System.Text.Json;
using JustSchwab.Services;
using Xunit;

namespace JustSchwab.Tests;

public class MarketTests
{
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
