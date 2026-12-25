using System.Text.RegularExpressions;

namespace JustSchwab.Models;

internal class Position(string code)
{
    public string code = code;
    public decimal qty, basis, real, income;
    public string kind = Regex.IsMatch(code, @"( \d{1,2}/\d{1,2}/\d{4} [\d.]+ [CP]$|\d{6}[CP]\d{8}$)") ?
        "期权" : Regex.IsMatch(code, "^912[A-Z0-9]{6}$") ? "美国国债" : "未分类";
    public decimal Units => qty * (kind == "期权" ? 100m : kind == "美国国债" ? .01m : 1m);
    public bool expired;
    public DateOnly last;
}
