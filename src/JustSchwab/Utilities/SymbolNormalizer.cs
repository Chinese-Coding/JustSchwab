using System.Text.RegularExpressions;

namespace JustSchwab.Utilities;

/// <summary>统一证券和期权代码的写法。</summary>
internal static partial class SymbolNormalizer
{
    /// <summary>
    /// 统一证券代码写法：去首尾空格、转大写、连续空白压成一个。
    /// </summary>
    public static string Normalize(string symbol)
    {
        return GetWhitespaceRegex().Replace(symbol.Trim().ToUpperInvariant(), " ");
    }

    /// <summary>匹配证券代码中的连续空白。</summary>
    [GeneratedRegex(@"\s+")]
    private static partial Regex GetWhitespaceRegex();
}
