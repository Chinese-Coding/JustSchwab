using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>
/// 账户的资金加权年化收益率（XIRR）。
/// </summary>
internal static class Returns
{
    // 时间太短时，年化会把很小的波动放大成离谱的数字。
    public const int MinimumDays = 30;

    // XIRR 按惯例一年算 365 天。
    private const double DaysPerYear = 365;

    // 求解区间（增长倍数 1 + r 的上下限），覆盖接近亏光到百万倍。
    private const double MinGrowth = 1e-6, MaxGrowth = 1e6;

    // 二分次数，远超 double 精度所需。
    private const int Iterations = 100;

    /// <summary>一笔资金进出。</summary>
    private record Move(DateOnly Day, decimal Amount);

    /// <summary>
    /// transfers 是出入金，value 是 today 的账户估值。求使“各笔入金按此利率增长到今天”等于估值的年利率。
    /// 没有出入金、时间不足或无解时返回 null。
    /// </summary>
    public static double? Annualized(IReadOnlyCollection<Trade> transfers, decimal value, DateOnly today)
    {
        if (transfers.Count == 0 || today.DayNumber - transfers.Min(t => t.Day).DayNumber < MinimumDays)
        {
            return null;
        }

        return Solve(
            [.. transfers.Select(t => ((today.DayNumber - t.Day.DayNumber) / DaysPerYear, (double)t.Cash))], value);
    }

    /// <summary>
    /// start 收盘到 end 收盘这段时间的资金加权收益率，不年化。
    /// 期初估值当作期初的一笔入金；期初为 0 时（开户当期）从第一笔出入金起算。
    /// </summary>
    public static double? Period(IEnumerable<Trade> transfers, decimal startValue, decimal endValue,
        DateOnly start, DateOnly end)
    {
        var moves = new List<Move>();
        foreach (var transfer in transfers)
        {
            if (transfer.Day > start && transfer.Day <= end)
            {
                moves.Add(new Move(transfer.Day, transfer.Cash));
            }
        }

        if (startValue != 0)
        {
            moves.Add(new Move(start, startValue));
        }

        if (moves.Count == 0)
        {
            return null;
        }

        double length = end.DayNumber - moves.Min(m => m.Day).DayNumber;
        return length <= 0
            ? null
            : Solve([.. moves.Select(m => ((end.DayNumber - m.Day.DayNumber) / length, (double)m.Amount))], endValue);
    }

    /// <summary>
    /// 求 r 使 Σ 金额 × (1 + r)^时间 = value。时间的单位决定 r 是哪段时间的收益率。
    /// </summary>
    private static double? Solve(List<(double Time, double Amount)> flows, decimal value)
    {
        // x = ln(1 + r)，在 r 为 -99.9999% 到约 1,000,000 倍之间二分。
        double Gap(double x) => flows.Sum(f => f.Amount * Math.Exp(x * f.Time)) - (double)value;

        double low = Math.Log(MinGrowth), high = Math.Log(MaxGrowth);
        var below = Gap(low);
        // 两端同号（或溢出）说明区间内找不到解。
        if (!(below * Gap(high) < 0))
        {
            return null;
        }

        for (var i = 0; i < Iterations; i++)
        {
            var middle = (low + high) / 2;
            if (Gap(middle) < 0 == below < 0)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return Math.Exp((low + high) / 2) - 1;
    }
}
