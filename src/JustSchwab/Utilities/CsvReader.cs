using Microsoft.VisualBasic.FileIO;

namespace JustSchwab.Utilities;

/// <summary>按列名读取嘉信导出的 CSV 文件。</summary>
internal static class CsvReader
{
    /// <summary>
    /// 读 CSV，每行返回“列名 → 值”。第一个包含全部 required 列的行当作表头，之前的行忽略。
    /// </summary>
    public static IEnumerable<Dictionary<string, string>> ReadRows(string path, params string[] required)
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
}
