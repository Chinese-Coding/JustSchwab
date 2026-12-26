using System.Text.RegularExpressions;

namespace JustSchwab.Models;

internal partial class Position(string code)
{
    public readonly string code = code;
    public decimal qty, basis, real, income;

    public string kind = OptionCodeRegex().IsMatch(code) ? "期权"
        : TreasuryCodeRegex().IsMatch(code) ? "美国国债" : "未分类";

    public decimal Units => qty * kind switch
    {
        "期权" => 100m,
        "美国国债" => .01m,
        _ => 1m
    };

    public bool expired;
    public DateOnly last;

    [GeneratedRegex(@"( \d{1,2}/\d{1,2}/\d{4} [\d.]+ [CP]$|\d{6}[CP]\d{8}$)")]
    private static partial Regex OptionCodeRegex();

    [GeneratedRegex("^912[A-Z0-9]{6}$")]
    private static partial Regex TreasuryCodeRegex();
}
