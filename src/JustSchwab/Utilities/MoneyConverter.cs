namespace JustSchwab.Utilities;

/// <summary>在美元和整数美分之间换算。</summary>
internal static class MoneyConverter
{
    /// <summary>一美元的美分数，库里的金额按美分存整数。</summary>
    private const int CentsPerDollar = 100;

    /// <summary>
    /// 美分转美元。
    /// </summary>
    /// <param name="cents">美分。</param>
    /// <returns>美元。</returns></summary>
    public static decimal ConvertCentsToDollars(long cents) => cents / (decimal)CentsPerDollar;

    /// <summary>
    /// 美元转美分，四舍五入。
    /// </summary>
    public static long ConvertDollarsToCents(decimal dollars)
    {
        return (long)decimal.Round(dollars * CentsPerDollar, 0, MidpointRounding.AwayFromZero);
    }
}
