using JustSchwab.Models;

namespace JustSchwab.Services;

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
internal record ManualInput(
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
/// 手动记账和导入时的业务规则。
/// </summary>
internal static class Entry
{
    /// <summary>
    /// 校验表单并生成一笔手记交易。
    /// </summary>
    /// <param name="input">表单内容。</param>
    /// <returns>待保存的交易；内容不合理时抛出异常。</returns>
    public static Trade CreateManualTrade(ManualInput input)
    {
        var action = input.Action;
        var symbol = Trade.NormalizeSymbol(input.Symbol);
        var quantity = Trade.ParseNumber(input.Quantity);
        var price = Trade.ParseNumber(input.Price);
        var fee = Trade.ParseNumber(input.Fee);
        var side = Book.GetPositionEffect(action);
        var expiry = Book.IsOptionExpiration(action);
        if (action is "Wire Received" or "Wire Sent" or "Service Fee" or "Bank Interest")
        {
            symbol = "";
            quantity = price = 0;
        }

        if (side == 0 && !expiry)
        {
            quantity = price = 0;
        }

        var asset = new Position(symbol) { Quantity = quantity };
        if ((action.Contains(" to ") || expiry) && asset.Kind != "期权")
        {
            throw new Exception("请填写完整期权合约");
        }

        if (quantity < 0 || price < 0 || fee < 0)
        {
            throw new Exception("数量、价格和费用必须为非负数");
        }

        // sign：付钱为 -1，收钱为 1。
        var sign = action is "Buy" or "Buy to Open" or "Buy to Close" or "Reinvest Shares" or "Wire Sent"
            or "Service Fee" or "NRA Tax Adj"
            ? -1
            : 1;
        // 净额留空时，买卖按 单位数 × 价格 × 方向 − 手续费 计算。
        decimal cash = 0;
        if (!string.IsNullOrWhiteSpace(input.Cash))
        {
            cash = Trade.ParseNumber(input.Cash) * sign;
        }
        else if (side != 0)
        {
            cash = asset.Units * price * sign - fee;
        }

        if (expiry ? cash != 0 : cash * sign <= 0 || Trade.ConvertDollarsToCents(cash) == 0)
        {
            throw new Exception("请检查净额或成交价，到期净额应为零");
        }

        return new Trade(DateOnly.ParseExact(input.Date, "yyyy-MM-dd"), action, symbol, quantity, price,
            Trade.ConvertDollarsToCents(cash), input.Note, "手记",
            feeInCents: string.IsNullOrWhiteSpace(input.Fee) ? null : Trade.ConvertDollarsToCents(fee));
    }

    /// <summary>
    /// 从持仓报价 CSV 里取出账本中已有代码的报价。
    /// </summary>
    /// <param name="path">CSV 文件路径。</param>
    /// <param name="book">当前账本。</param>
    /// <returns>代码到报价。</returns>
    public static Dictionary<string, decimal> ReadQuotesFromFile(string path, Book book)
    {
        var prices = new Dictionary<string, decimal>();
        foreach (var row in Trade.ReadCsvRows(path, "Symbol", "Price"))
        {
            var symbol = Trade.NormalizeSymbol(row["Symbol"]);
            // 嘉信用这几种写法表示没有价格。
            if (book.Assets.ContainsKey(symbol) && row["Price"] is not ("" or "--" or "N/A" or "-"))
            {
                prices[symbol] = Trade.ParseNumber(row["Price"]);
            }
        }

        return prices;
    }

    /// <summary>
    /// 导入的交易是否可能已经手动记过：日期、代码、数量相同。
    /// </summary>
    /// <param name="rows">账本里的交易。</param>
    /// <param name="incoming">待导入的一笔。</param>
    /// <returns>疑似重复时为 true。</returns>
    public static bool MatchesManual(IReadOnlyList<Trade> rows, Trade incoming) =>
        rows.Any(r => r.TradeDate == incoming.TradeDate && r.Symbol == incoming.Symbol && r.Source == "手记"
                      && Math.Abs(incoming.Quantity) == Math.Abs(r.Quantity));
}
