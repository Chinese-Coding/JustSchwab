using JustSchwab.Utilities;

namespace JustSchwab.Services;

/// <summary>导入账本中已有持仓的报价。</summary>
internal static class QuoteImporter
{
    /// <summary>
    /// 从持仓报价 CSV 里取出账本中已有代码的报价。
    /// </summary>
    /// <param name="path">CSV 文件路径。</param>
    /// <param name="book">当前账本。</param>
    /// <returns>代码到报价。</returns>
    public static Dictionary<string, decimal> ReadFromFile(string path, Book book)
    {
        var prices = new Dictionary<string, decimal>();
        foreach (var row in CsvReader.ReadRows(path, "Symbol", "Price"))
        {
            var symbol = SymbolNormalizer.Normalize(row["Symbol"]);
            // 嘉信用这几种写法表示没有价格。
            if (book.Assets.ContainsKey(symbol) && row["Price"] is not ("" or "--" or "N/A" or "-"))
            {
                prices[symbol] = NumberParser.Parse(row["Price"]);
            }
        }

        return prices;
    }
}
