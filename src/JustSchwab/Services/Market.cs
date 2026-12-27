using System.Text.Json;
using System.Text.RegularExpressions;
using JustSchwab.Models;

namespace JustSchwab.Services;

// 从 Yahoo Finance 获取报价。
internal static partial class Market
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(9) };

    // 交易日和期权到期日按美东日期算。Windows 在 InvariantGlobalization 下只认 Windows 时区名。
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "Eastern Standard Time" : "America/New_York");

    internal static DateOnly EasternDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Eastern).DateTime);

    public static DateOnly Today() => EasternDate(DateTimeOffset.UtcNow);

    // 把账本里的代码转成 Yahoo 的代码；返回 null 表示无法自动查询。
    public static string? Ticker(Position p)
    {
        if (p.kind == "美国国债")
        {
            return null;
        }

        var code = p.code;
        // 期权格式“代码 到期日 行权价 P/C”，转成 代码 + yyMMdd + P/C + 8 位行权价（行权价 × 1000）。
        if (p.kind == "期权")
        {
            var parts = code.Split(' ');
            if (parts.Length != 4
                || !DateOnly.TryParseExact(parts[1], "M/d/yyyy", out var expiry)
                || expiry < Today()
                || !decimal.TryParse(parts[2], out var strike)
                || !OptionRootRegex().IsMatch(parts[0]) ||
                parts[3] is not ("P" or "C")
               )
            {
                return null;
            }

            var scaled = strike * 1000;
            if (scaled != decimal.Truncate(scaled) || scaled is <= 0 or >= 100000000)
            {
                return null;
            }

            return $"{parts[0]}{expiry:yyMMdd}{parts[3]}{scaled:00000000}";
        }

        if (!TickerCodeRegex().IsMatch(code))
        {
            return null;
        }

        // todo: 目前只能处理 BRK (伯克希尔哈撒韦) 这家公司, 其他的目前处理不了
        return code is "BRKA" or "BRKB" ? "BRK-" + code[^1] : code.Replace('.', '-');
    }

    // 解析返回的 JSON。代码或币种不符、价格不大于 0、时间超过 5 天前或超前 10 分钟以上都视为异常。
    internal static (decimal Price, DateTimeOffset Time) Parse(string json, string ticker)
    {
        using var doc = JsonDocument.Parse(json);
        var meta = doc.RootElement.GetProperty("chart").GetProperty("result")[0].GetProperty("meta");
        var time = DateTimeOffset.FromUnixTimeSeconds(meta.GetProperty("regularMarketTime").GetInt64());
        var price = meta.GetProperty("regularMarketPrice").GetDecimal();
        var age = DateTimeOffset.UtcNow - time;
        if (meta.GetProperty("symbol").GetString() != ticker
            || meta.GetProperty("currency").GetString() != "USD"
            || price <= 0 || age.TotalDays > 5 || age.TotalMinutes < -10
           )
        {
            throw new InvalidDataException("代码、币种或报价时间异常");
        }

        return (price, time);
    }

    public static async Task<(decimal Price, DateTimeOffset Time)> Fetch(string ticker)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(ticker)}?interval=1d&range=5d");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        using var response = await Client.SendAsync(req);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(), ticker);
    }

    [GeneratedRegex("^[A-Z]{1,6}$")]
    private static partial Regex OptionRootRegex();

    [GeneratedRegex("^[A-Z]{1,6}([.-][A-Z])?$")]
    private static partial Regex TickerCodeRegex();
}
