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
