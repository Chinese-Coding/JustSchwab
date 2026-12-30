namespace JustSchwab.Services;

/// <summary>按嘉信操作名称判断现金分配和持仓变动。</summary>
internal static class TradeActions
{
    /// <summary>税前股息，包括以再投资形式发放的股息。</summary>
    public static bool IsDividend(string action) =>
        action is "Qualified Dividend" or "Cash Dividend" or "Reinvest Dividend" or "Non-Qualified Div";

    /// <summary>
    /// 是否为股息的预扣税或境外税。
    /// </summary>
    /// <param name="action">嘉信操作名。</param>
    /// <returns>是税款时为 true。</returns>
    public static bool IsDividendTax(string action) =>
        action is "NRA Tax Adj" or "NRA Tax" or "NRA Withholding" or "Foreign Tax Paid";

    /// <summary>判断嘉信操作是否表示期权到期。</summary>
    public static bool IsOptionExpiration(string action)
    {
        return action is "Expired" or "Expiration" or "Option Expiration" or "Option Expired";
    }

    /// <summary>
    /// 操作对持仓的影响：1 买入开多，-1 卖出开空，2 卖出平多，-2 买入平空，0 不影响持仓。
    /// </summary>
    public static int GetPositionEffect(string action)
    {
        return action switch
        {
            "Buy" or "Reinvest Shares" or "Buy to Open" => 1,
            "Sell Short" or "Sell to Open" => -1,
            "Sell" or "Sell to Close" or "Redemption" or "Matured" => 2,
            "Buy to Cover" or "Buy to Close" => -2,
            _ => 0
        };
    }
}
