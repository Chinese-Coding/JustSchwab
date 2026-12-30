namespace JustSchwab.Data;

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

/// <summary>手动指定的证券类别。</summary>
internal record Category(
    string Symbol,
    string Kind,
    DateTimeOffset InsertTime,
    DateTimeOffset UpdateTime
);

/// <summary>一条操作记录。</summary>
internal record Audit(long Id, DateTimeOffset InsertTime, string Action, string Detail);
