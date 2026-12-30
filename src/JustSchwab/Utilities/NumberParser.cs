using System.Globalization;

namespace JustSchwab.Utilities;

/// <summary>解析手动输入和导入文件中的数字。</summary>
internal static class NumberParser
{
    /// <summary>
    /// 解析金额文本，支持 $、千分位和括号表示的负数；空白按 0 处理。
    /// </summary>
    public static decimal Parse(string textValue)
    {
        if (string.IsNullOrWhiteSpace(textValue))
        {
            return 0;
        }

        // 不用 decimal.Parse：它的异常信息带原文，会把金额或价格写进日志。
        var text = textValue.Replace("$", "");
        const NumberStyles AllowedStyles = NumberStyles.Number | NumberStyles.AllowParentheses;
        return decimal.TryParse(text, AllowedStyles, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException("数字格式不正确");
    }
}
