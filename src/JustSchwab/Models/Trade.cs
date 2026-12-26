using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JustSchwab.Services;
using Microsoft.VisualBasic.FileIO;

namespace JustSchwab.Models;

internal partial record Trade(
    DateOnly Day,
    string Action,
    string Symbol,
    decimal Qty,
    decimal Price,
    long Cents,
    string Note,
    string Source,
    long Id = 0,
    DateTimeOffset? Added = null)
{
    public string Method => Source switch { "手记" => "手动添加", "嘉信" => "嘉信导入", _ => Source + " 导入" };
    public decimal Cash => Cents / 100m;

    public static string Code(string s)
    {
        return WhitespaceRegex().Replace(s.Trim().ToUpperInvariant(), " ");
    }

    public static decimal Number(string s)
    {
        return string.IsNullOrWhiteSpace(s)
            ? 0
            : decimal.Parse(s.Replace("$", ""), NumberStyles.Number | NumberStyles.AllowParentheses,
                CultureInfo.InvariantCulture);
    }

    public static long Money(decimal n)
    {
        return (long)decimal.Round(n * 100, 0, MidpointRounding.AwayFromZero);
    }

    public static IEnumerable<Dictionary<string, string>> Csv(string path, params string[] required)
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

    public static List<Trade> Read(string path)
    {
        IEnumerable<Dictionary<string, string>> rows;
        var json = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        if (json)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            rows =
            [
                .. doc.RootElement
                    .GetProperty("BrokerageTransactions")
                    .EnumerateArray()
                    .Select(e => e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString().Trim()))
            ];
        }
        else
        {
            rows = Csv(path, "Date", "Action", "Symbol", "Quantity", "Amount");
        }

        return
        [
            .. rows.Select(r =>
            {
                var date = r["Date"].Split(' ')[0];
                var action = r["Action"];
                if (string.IsNullOrWhiteSpace(r["Amount"]) && action != "Journal" && !Book.Expiry(action))
                {
                    throw new FormatException(date + " " + action + " 缺少净额");
                }

                return new Trade(
                    DateOnly.ParseExact(date, "M/d/yyyy", CultureInfo.InvariantCulture),
                    action,
                    Code(r["Symbol"]), Number(r["Quantity"]),
                    Number(r.GetValueOrDefault("Price", "")),
                    Money(Number(r["Amount"])),
                    r.GetValueOrDefault("Description", "") + " " + r["Date"],
                    json ? "JSON" : "CSV");
            }).Reverse().OrderBy(t => t.Day)
        ];
    }

    // 按次数匹配。文件中超出已有笔数的相同成交仍需入账。
    public static List<Trade> NewRows(IEnumerable<Trade> existing, IEnumerable<Trade> incoming)
    {
        var counts = existing.CountBy(t => (t.Day, t.Action, t.Symbol, t.Qty, t.Cents)).ToDictionary();
        var result = new List<Trade>();
        foreach (var t in incoming)
        {
            var key = (t.Day, t.Action, t.Symbol, t.Qty, t.Cents);
            if (counts.GetValueOrDefault(key) > 0)
            {
                counts[key]--;
            }
            else
            {
                result.Add(t);
            }
        }

        return result;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
