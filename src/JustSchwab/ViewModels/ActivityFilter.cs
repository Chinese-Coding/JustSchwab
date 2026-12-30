using JustSchwab.Services;

namespace JustSchwab.ViewModels;

/// <summary>
/// 交易流水页的“交易类型”下拉筛选。
/// </summary>
internal static class ActivityFilter
{
    /// <summary>
    /// 先把嘉信的原始操作名归到中文大类，再和下拉框选中项比较。
    /// </summary>
    public static bool Matches(string? selected, string action)
    {
        var kind = action switch
        {
            _ when TradeActions.IsDividend(action) => "分红",
            _ when TradeActions.IsDividendTax(action) => "股息扣税",
            "Reinvest Shares" => "再投资买入",
            "Buy" or "Buy to Cover" => "买入",
            "Sell" or "Sell Short" => "卖出",
            "Buy to Open" or "Sell to Open" or "Buy to Close" or "Sell to Close" => "期权交易",
            "Matured" or "Redemption" => "到期与兑付",
            "Wire Received" or "Wire Sent" or "MoneyLink Transfer" or "MoneyLink Deposit" or "MoneyLink Withdrawal"
                or "ACH Deposit" or "ACH Withdrawal" => "出入金",
            "Credit Interest" or "Bank Interest" or "Bond Interest" or "Margin Interest" => "利息",
            "Service Fee" => "费用",
            "Journal" => "转账",
            "Long Term Cap Gain" or "Short Term Cap Gain" => "资本利得分配",
            _ when TradeActions.IsOptionExpiration(action) => "到期与兑付",
            _ => "其他"
        };
        return selected switch
        {
            "分红及扣税" => kind is "分红" or "股息扣税",
            "全部交易类型" or null => true,
            _ => kind == selected
        };
    }
}
