using JustSchwab.Utilities;

namespace JustSchwab.Models;

/// <summary>
/// 一笔流水，对应数据库 trades 表的一行。
/// NetAmountInCents 是净额（美分，用整数避免舍入误差）：收到钱为正，付出钱为负。
/// FeeInCents 是手续费（美分），已含在 NetAmountInCents 里；null 表示没有记录。
/// Source 是来源：手记 / CSV / JSON。InsertTime 是写入账本的时间，同一批导入的值相同。
/// </summary>
internal record Trade(
    long Id,
    DateOnly TradeDate,
    string Action,
    string Symbol,
    decimal Quantity,
    decimal Price,
    long NetAmountInCents,
    string Note,
    string Source,
    long? FeeInCents,
    DateTimeOffset InsertTime,
    DateTimeOffset UpdateTime
)
{
    /// <summary>新建流水，保存时分配主键并填写两个时间。</summary>
    public Trade(
        DateOnly tradeDate,
        string action,
        string symbol,
        decimal quantity,
        decimal price,
        long netAmountInCents,
        string note,
        string source,
        long? feeInCents = null
    ) : this(0, tradeDate, action, symbol, quantity, price,
        netAmountInCents, note, source, feeInCents, default, default)
    {
    }

    public string EntryMethod => Source switch { "手记" => "手动添加", "嘉信" => "嘉信导入", _ => Source + " 导入" };
    public decimal NetAmountInDollars => MoneyConverter.ConvertCentsToDollars(NetAmountInCents);
}

/// <summary>
/// “记一笔”表单里填写的原始文本。
/// </summary>
/// <param name="Date">交易日，yyyy-MM-dd。</param>
/// <param name="Action">嘉信操作名。</param>
/// <param name="Symbol">证券或完整合约。</param>
/// <param name="Quantity">数量或面值。</param>
/// <param name="Price">成交价。</param>
/// <param name="Fee">手续费，可空。</param>
/// <param name="Cash">含费净额（正数），买卖可空。</param>
/// <param name="Note">备注。</param>
internal record ManualTradeInput(
    string Date,
    string Action,
    string Symbol,
    string Quantity,
    string Price,
    string Fee,
    string Cash,
    string Note
);

/// <summary>
/// 一次平仓：对应的交易、平掉的数量和分摊到的成本。
/// </summary>
internal record TradeClosing(Trade Trade, decimal Quantity, decimal Cost)
{
    public decimal Gain => Trade.NetAmountInDollars - Cost;
}
