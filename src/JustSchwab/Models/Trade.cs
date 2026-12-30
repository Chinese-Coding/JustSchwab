using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JustSchwab.Services;
using Microsoft.VisualBasic.FileIO;

namespace JustSchwab.Models;

/// <summary>
/// 一笔流水，对应数据库 trades 表的一行。
/// NetAmountInCents 是净额（美分，用整数避免舍入误差）：收到钱为正，付出钱为负。
/// FeeInCents 是手续费（美分），已含在 NetAmountInCents 里；null 表示没有记录。
/// Source 是来源：手记 / CSV / JSON。InsertTime 是写入账本的时间，同一批导入的值相同。
/// </summary>
internal partial record Trade(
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
    public Trade(DateOnly tradeDate, string action, string symbol, decimal quantity, decimal price,
        long netAmountInCents, string note, string source, long? feeInCents = null)
        : this(0, tradeDate, action, symbol, quantity, price, netAmountInCents, note, source, feeInCents, default, default)
    {
    }

    public string EntryMethod => Source switch { "手记" => "手动添加", "嘉信" => "嘉信导入", _ => Source + " 导入" };
    public decimal NetAmountInDollars => ConvertCentsToDollars(NetAmountInCents);

    /// <summary>一美元的美分数，库里的金额按美分存整数。</summary>
    private const int CentsPerDollar = 100;

    /// <summary>
    /// 美分转美元。
    /// </summary>
    /// <param name="cents">美分。</param>
    /// <returns>美元。</returns>
    public static decimal ConvertCentsToDollars(long cents) => cents / (decimal)CentsPerDollar;

    /// <summary>
    /// 统一证券代码写法：去首尾空格、转大写、连续空白压成一个。
    /// </summary>
    public static string NormalizeSymbol(string symbol)
    {
        return GetWhitespaceRegex().Replace(symbol.Trim().ToUpperInvariant(), " ");
    }

    /// <summary>
    /// 解析金额文本，支持 $、千分位和括号表示的负数；空白按 0 处理。
    /// </summary>
    public static decimal ParseNumber(string textValue)
    {
        if (string.IsNullOrWhiteSpace(textValue))
        {
            return 0;
        }

        // 不用 decimal.Parse：它的异常信息带原文，会把金额或价格写进日志。
        var text = textValue.Replace("$", "");
        const NumberStyles style = NumberStyles.Number | NumberStyles.AllowParentheses;
        return decimal.TryParse(text, style, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException("数字格式不正确");
    }

    /// <summary>
    /// 美元转美分，四舍五入。
    /// </summary>
    public static long ConvertDollarsToCents(decimal dollars)
    {
        return (long)decimal.Round(dollars * CentsPerDollar, 0, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 读 CSV，每行返回“列名 → 值”。第一个包含全部 required 列的行当作表头，之前的行忽略。
    /// </summary>
    public static IEnumerable<Dictionary<string, string>> ReadCsvRows(string path, params string[] required)
    {
        using var reader = new TextFieldParser(path);
        reader.SetDelimiters(",");
        string[]? header = null;
        while (!reader.EndOfData)
        {
            var fields = reader.ReadFields()!;
            if (header == null)
            {
                if (required.All(fields.Contains))
                {
                    header = fields;
                }

                continue;
            }

            if (fields[0] == "Transactions Total")
            {
                continue;
            }

            if (fields.Length < header.Length)
            {
                throw new FormatException("CSV 列数不足");
            }

            var row = new Dictionary<string, string>();
            for (var i = 0; i < header.Length; i++)
            {
                row[header[i]] = fields[i].Trim();
            }

            yield return row;
        }

        if (header == null)
        {
            throw new FormatException("表头缺少 " + string.Join(", ", required));
        }
    }

    /// <summary>
    /// 读嘉信导出的 CSV 或 JSON，返回按日期从早到晚排列的交易。
    /// </summary>
    public static List<Trade> ReadTradesFromFile(string path)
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
                ReadCsvRows(path, "Date", "Action", "Symbol", "Quantity", "Amount")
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
        if (string.IsNullOrWhiteSpace(fields["Amount"]) && action != "Journal" && !Book.IsOptionExpiration(action))
        {
            throw new FormatException(date + " " + action + " 缺少净额");
        }

        // 文件没有手续费列时记为 null，有列但为空表示没有手续费。
        long? fee = fields.TryGetValue("Fees & Comm", out var text) ? ConvertDollarsToCents(ParseNumber(text)) : null;

        return new Trade(
            DateOnly.ParseExact(date, "M/d/yyyy", CultureInfo.InvariantCulture),
            action,
            NormalizeSymbol(fields["Symbol"]), ParseNumber(fields["Quantity"]),
            ParseNumber(fields.GetValueOrDefault("Price", "")),
            ConvertDollarsToCents(ParseNumber(fields["Amount"])),
            fields.GetValueOrDefault("Description", "") + " " + fields["Date"],
            source,
            fee
        );
    }

    /// <summary>手续费可能在后一次导入时补齐，因此不参与成交匹配。</summary>
    private readonly record struct MatchKey(DateOnly TradeDate, string Action, string Symbol, decimal Quantity, long NetAmountInCents);

    private MatchKey Key => new(TradeDate, Action, Symbol, Quantity, NetAmountInCents);

    /// <summary>
    /// 按次数匹配。文件中超出已有笔数的相同成交仍需入账。
    /// </summary>
    public static List<Trade> FindNewTrades(IEnumerable<Trade> existing, IEnumerable<Trade> incoming)
    {
        var counts = new Dictionary<MatchKey, int>();
        foreach (var trade in existing)
        {
            counts[trade.Key] = counts.GetValueOrDefault(trade.Key) + 1;
        }

        var result = new List<Trade>();
        foreach (var trade in incoming)
        {
            var key = trade.Key;
            if (counts.GetValueOrDefault(key) > 0)
            {
                counts[key]--;
            }
            else
            {
                result.Add(trade);
            }
        }

        return result;
    }

    /// <summary>
    /// 按与 FindNewTrades 相同的条件匹配，返回可以补填手续费的已有记录（FeeInCents 已填入新值）。
    /// </summary>
    public static List<Trade> FindFeeUpdates(IEnumerable<Trade> existing, IEnumerable<Trade> incoming)
    {
        var matches = new Dictionary<MatchKey, Queue<Trade>>();
        foreach (var trade in existing)
        {
            if (!matches.TryGetValue(trade.Key, out var queue))
            {
                queue = new Queue<Trade>();
                matches.Add(trade.Key, queue);
            }

            queue.Enqueue(trade);
        }

        var result = new List<Trade>();
        foreach (var trade in incoming)
        {
            if (matches.TryGetValue(trade.Key, out var queue)
                && queue.TryDequeue(out var old) && old.FeeInCents == null && trade.FeeInCents != null)
            {
                result.Add(old with { FeeInCents = trade.FeeInCents });
            }
        }

        return result;
    }

    /// <summary>匹配证券代码中的连续空白。</summary>
    [GeneratedRegex(@"\s+")]
    private static partial Regex GetWhitespaceRegex();
}
