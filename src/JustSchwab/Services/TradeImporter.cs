using System.Globalization;
using System.Text.Json;
using JustSchwab.Models;
using JustSchwab.Utilities;

namespace JustSchwab.Services;

/// <summary>读取嘉信交易文件并解析为按日期排列的流水。</summary>
internal static class TradeImporter
{
    /// <summary>
    /// 读嘉信导出的 CSV 或 JSON，返回按日期从早到晚排列的交易。
    /// </summary>
    public static List<Trade> ReadFromFile(string path)
    {
        var trades = new List<Trade>();
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var transactions = doc.RootElement.GetProperty("BrokerageTransactions");
            foreach (var transaction in transactions.EnumerateArray())
            {
                var fields = new Dictionary<string, string>();
                foreach (var field in transaction.EnumerateObject())
                {
                    fields.Add(field.Name, field.Value.ToString().Trim());
                }

                trades.Add(ParseTrade(fields, "JSON"));
            }
        }
        else
        {
            trades.AddRange(
                CsvReader.ReadRows(path, "Date", "Action", "Symbol", "Quantity", "Amount")
                    .Select(row => ParseTrade(row, "CSV"))
            );
        }

        // 先倒序再按日期稳定排序，使同一天内的交易顺序与文件中相反（嘉信文件是新的在前）。
        trades.Reverse();
        return [.. trades.OrderBy(t => t.TradeDate)];
    }

    /// <summary>
    /// 把文件里的一行转成交易。
    /// </summary>
    /// <param name="fields">列名到值。</param>
    /// <param name="source">来源格式。</param>
    /// <returns>交易。</returns>
    private static Trade ParseTrade(Dictionary<string, string> fields, string source)
    {
        // 日期可能写成 "a as of b"，取第一个日期；原文会保留在备注里。
        var date = fields["Date"].Split(' ')[0];
        var action = fields["Action"];
        if (string.IsNullOrWhiteSpace(fields["Amount"]) && action != "Journal" && !TradeActions.IsOptionExpiration(action))
        {
            throw new FormatException(date + " " + action + " 缺少净额");
        }

        // 文件没有手续费列时记为 null，有列但为空表示没有手续费。
        long? fee = fields.TryGetValue("Fees & Comm", out var text)
            ? MoneyConverter.ConvertDollarsToCents(NumberParser.Parse(text))
            : null;

        return new Trade(
            DateOnly.ParseExact(date, "M/d/yyyy", CultureInfo.InvariantCulture),
            action,
            SymbolNormalizer.Normalize(fields["Symbol"]),
            NumberParser.Parse(fields["Quantity"]),
            NumberParser.Parse(fields.GetValueOrDefault("Price", "")),
            MoneyConverter.ConvertDollarsToCents(NumberParser.Parse(fields["Amount"])),
            fields.GetValueOrDefault("Description", "") + " " + fields["Date"],
            source,
            fee
        );
    }
}
