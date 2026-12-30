using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>
/// 从 Yahoo Finance 获取报价。
/// </summary>
internal static partial class Market
{
    // 超时 9 秒：启动时会自动刷新，单个代码不能让用户等太久。
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(9);

    // 超过 5 天（覆盖周末加节假日）的报价视为过期。
    private const int MaxQuoteAgeDays = 5;

    // 允许本机时钟比行情服务器慢 10 分钟。
    private const int MaxClockSkewMinutes = 10;

    // 期权代码里行权价按 1000 倍写成 8 位整数。
    private const int StrikeScale = 1000;
    private const int StrikeLimit = 100_000_000;

    private static readonly HttpClient Client = new() { Timeout = RequestTimeout };

    // 交易日和期权到期日按美东日期算。Windows 在 InvariantGlobalization 下只认 Windows 时区名。
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "Eastern Standard Time" : "America/New_York");

    /// <summary>按美东时区确定交易日。</summary>
    internal static DateOnly GetEasternDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Eastern).DateTime);

    /// <summary>取得当前美东日期。</summary>
    public static DateOnly GetCurrentMarketDate() => GetEasternDate(DateTimeOffset.UtcNow);


    /// <summary>
    /// 把账本里的代码转成 Yahoo 或者 massive 的代码；返回 null 表示无法自动查询。
    /// </summary>
    public static string? GetTickerSymbol(string kind, string code, bool massive = false)
    {
        switch (kind)
        {
            case "美国国债":
                return null;
            case "期权":
                if (massive)
                {
                    return GetOptionSymbol(code, DateOnly.MinValue) is { } option ? "O:" + option : null;
                }

                return GetOptionSymbol(code, GetCurrentMarketDate());
        }

        if (!GetTickerCodeRegex().IsMatch(code))
        {
            return null;
        }

        // todo: 目前只能处理 BRK (伯克希尔哈撒韦) 这家公司, 其他的目前处理不了
        // 股票类别的分隔符两家不同：Yahoo 写作 BRK-B，Massive 写作 BRK.B。
        var separator = massive ? '.' : '-';
        return code is "BRKA" or "BRKB"
            ? "BRK" + separator + code[^1]
            : code.Replace('.', separator).Replace('-', separator);
    }

    /// <summary>
    /// 期权格式“代码 到期日 行权价 P/C”，转成 代码 + yyMMdd + P/C + 8 位行权价（行权价 × 1000）。
    /// 无法识别，或到期日早于 earliest 时返回 null。
    /// </summary>
    private static string? GetOptionSymbol(string code, DateOnly earliest)
    {
        var parts = code.Split(' ');
        if (parts.Length != 4
            || !DateOnly.TryParseExact(parts[1], "M/d/yyyy", out var expiry)
            || expiry < earliest
            || !decimal.TryParse(parts[2], out var strike)
            || !GetOptionRootRegex().IsMatch(parts[0])
            || parts[3] is not ("P" or "C")
           )
        {
            return null;
        }

        var scaled = strike * StrikeScale;
        if (scaled != decimal.Truncate(scaled) || scaled is <= 0 or >= StrikeLimit)
        {
            return null;
        }

        return $"{parts[0]}{expiry:yyMMdd}{parts[3]}{scaled:00000000}";
    }


    /// <summary>
    /// 解析日线：交易日 → 收盘价。区间内没有成交时返回空。
    /// </summary>
    internal static Dictionary<DateOnly, decimal> ParseBars(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var bars = new Dictionary<DateOnly, decimal>();
        if (doc.RootElement.TryGetProperty("results", out var results))
        {
            foreach (var bar in results.EnumerateArray())
            {
                var time = DateTimeOffset.FromUnixTimeMilliseconds(bar.GetProperty("t").GetInt64());
                bars[GetEasternDate(time)] = bar.GetProperty("c").GetDecimal();
            }
        }

        return bars;
    }

    /// <summary>
    /// 从 Massive 取未按拆股调整的日收盘价。key 放在请求头里，不会出现在网址和错误信息中。
    /// </summary>
    public static async Task<Dictionary<DateOnly, decimal>> FetchHistoryAsync(string key, string ticker, DateOnly from,
        DateOnly to)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.massive.com/v2/aggs/ticker/{Uri.EscapeDataString(ticker)}/range/1/day/{from:yyyy-MM-dd}/{to:yyyy-MM-dd}?adjusted=false&sort=asc&limit=50000");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Client.SendAsync(req);
        response.EnsureSuccessStatusCode();
        return ParseBars(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// 从环境变量里面读取 massive 的 key
    /// </summary>
    public static string? GetMassiveApiKey()
    {
        const string ApiKeyVariable = "MASSIVE_API_KEY";
        var value = Environment.GetEnvironmentVariable(ApiKeyVariable);
        return !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    }

    /// <summary>
    /// 解析返回的 JSON。代码或币种不符、价格不大于 0、时间超过 5 天前或超前 10 分钟以上都视为异常。
    /// </summary>
    internal static (decimal Price, DateTimeOffset Time) ParseQuote(string json, string ticker)
    {
        using var doc = JsonDocument.Parse(json);
        var meta = doc.RootElement.GetProperty("chart").GetProperty("result")[0].GetProperty("meta");
        var time = DateTimeOffset.FromUnixTimeSeconds(meta.GetProperty("regularMarketTime").GetInt64());
        var price = meta.GetProperty("regularMarketPrice").GetDecimal();
        var age = DateTimeOffset.UtcNow - time;
        if (meta.GetProperty("symbol").GetString() != ticker
            || meta.GetProperty("currency").GetString() != "USD"
            || price <= 0 || age.TotalDays > MaxQuoteAgeDays || age.TotalMinutes < -MaxClockSkewMinutes
           )
        {
            throw new InvalidDataException("代码、币种或报价时间异常");
        }

        return (price, time);
    }

    /// <summary>请求并校验 Yahoo 的美元报价和行情时间。</summary>
    public static async Task<(decimal Price, DateTimeOffset Time)> FetchQuoteAsync(string ticker)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(ticker)}?interval=1d&range=5d");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        using var response = await Client.SendAsync(req);
        response.EnsureSuccessStatusCode();
        return ParseQuote(await response.Content.ReadAsStringAsync(), ticker);
    }

    /// <summary>匹配可用于期权查询的标的代码。</summary>
    [GeneratedRegex("^[A-Z]{1,6}$")]
    private static partial Regex GetOptionRootRegex();

    /// <summary>匹配普通股票及带类别后缀的代码。</summary>
    [GeneratedRegex("^[A-Z]{1,6}([.-][A-Z])?$")]
    private static partial Regex GetTickerCodeRegex();
}
