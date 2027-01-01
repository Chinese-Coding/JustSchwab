namespace JustSchwab.Models;

/// <summary>最新报价，更新时间保留原始 UTC 文本。</summary>
internal record Quote(
    string Symbol,
    decimal Price,
    string QuoteTime,
    DateTimeOffset InsertTime,
    DateTimeOffset UpdateTime
);

/// <summary>估值日收盘价。</summary>
internal record ClosingPrice(
    string Symbol,
    DateOnly Day,
    decimal Price,
    string Source,
    DateTimeOffset InsertTime,
    DateTimeOffset UpdateTime
);

/// <summary>
/// 一个代码的报价查询结果。
/// </summary>
/// <param name="Code">账本里的代码。</param>
/// <param name="Price">报价；查询失败时为 0。</param>
/// <param name="Time">报价时间（库里的 UTC 写法）。</param>
/// <param name="Error">失败原因；成功时为空。</param>
internal record QuoteResult(string Code, decimal Price, string Time, string Error);

/// <summary>仅成功的报价和对应时间可写入账本，未更新的持仓保留原值。</summary>
internal record QuoteUpdateResult(
    Dictionary<string, decimal> Prices,
    Dictionary<string, string> Times,
    List<QuoteResult> Failed
);

/// <summary>
/// 某个代码缺少收盘价的月末。
/// </summary>
/// <param name="Code">账本里的代码。</param>
/// <param name="Ticker">查询用的代码；null 表示无法自动查询，只能手填。</param>
/// <param name="MonthEnds">缺价格的月末日期。</param>
internal record MissingClosingPrice(string Code, string? Ticker, List<DateOnly> MonthEnds);

/// <summary>
/// 一次补齐的结果。
/// </summary>
/// <param name="Filled">保存的价格个数。</param>
/// <param name="Failed">查询或保存失败的代码和原因。</param>
internal record HistoryFillResult(int Filled, List<string> Failed);
