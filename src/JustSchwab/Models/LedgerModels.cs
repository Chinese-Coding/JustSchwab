namespace JustSchwab.Models;

/// <summary>手动指定的证券类别。</summary>
internal record Category(
    string Symbol,
    string Kind,
    DateTimeOffset InsertTime,
    DateTimeOffset UpdateTime
);

/// <summary>一条操作记录。</summary>
internal record AuditEntry(long Id, DateTimeOffset InsertTime, string Action, string Detail);

/// <summary>一行流水的原始交易、净额及按合并口径计算的手续费。</summary>
internal record LedgerLine(Trade[] Trades, decimal Cash, decimal Fee);

/// <summary>
/// 交易流水页筛选后的行和合计。
/// </summary>
/// <param name="Lines">通过筛选的行；合并行包含多笔交易。</param>
/// <param name="Count">行里的交易笔数。</param>
/// <param name="Cash">净额合计。</param>
/// <param name="Fees">手续费合计，合并行的税款也计入。</param>
/// <param name="UnknownFees">没有手续费记录的买卖笔数。</param>
internal record LedgerSummary(List<LedgerLine> Lines, int Count, decimal Cash, decimal Fees, int UnknownFees);
