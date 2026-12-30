using JustSchwab.Data;
using JustSchwab.Models;

namespace JustSchwab.Services;

/// <summary>
/// 一个代码的报价查询结果。
/// </summary>
/// <param name="Code">账本里的代码。</param>
/// <param name="Price">报价；查询失败时为 0。</param>
/// <param name="Time">报价时间（库里的 UTC 写法）。</param>
/// <param name="Error">失败原因；成功时为空。</param>
internal record QuoteResult(string Code, decimal Price, string Time, string Error);

/// <summary>仅成功的报价和对应时间可写入账本，未更新的持仓保留原值。</summary>
internal record QuoteBatch(Dictionary<string, decimal> Prices, Dictionary<string, string> Times,
    List<QuoteResult> Failed);

/// <summary>
/// 批量查询持仓报价，不涉及界面。
/// </summary>
internal static class QuoteUpdate
{
    /// <summary>同时查询的代码数。Yahoo 没有公开限额，取小值避免被限流。</summary>
    private const int MaxParallel = 3;

    /// <summary>
    /// 并发查询报价，单个代码失败不影响其他代码。
    /// </summary>
    /// <param name="holdings">要查询的持仓。</param>
    /// <returns>可写入的报价和未更新的持仓。</returns>
    public static async Task<QuoteBatch> FetchAll(IReadOnlyList<Position> holdings)
    {
        using var limit = new SemaphoreSlim(MaxParallel);
        var requests = holdings.Select(position => FetchOne(position, limit));
        var results = await Task.WhenAll(requests);
        return Collect(results);
    }

    /// <summary>按账本代码配对报价和时间，单独保留失败信息。</summary>
    internal static QuoteBatch Collect(IEnumerable<QuoteResult> results)
    {
        var batch = new QuoteBatch(new(), new(), []);
        foreach (var result in results)
        {
            if (result.Price > 0)
            {
                batch.Prices.Add(result.Code, result.Price);
                batch.Times.Add(result.Code, result.Time);
            }
            else
            {
                batch.Failed.Add(result);
            }
        }

        return batch;
    }

    /// <summary>
    /// 查询一个持仓的报价。
    /// </summary>
    /// <param name="position">持仓。</param>
    /// <param name="limit">控制并发数。</param>
    /// <returns>查询结果。</returns>
    private static async Task<QuoteResult> FetchOne(Position position, SemaphoreSlim limit)
    {
        await limit.WaitAsync();
        try
        {
            var ticker = Market.Ticker(position.kind, position.code);
            if (ticker == null)
            {
                return new QuoteResult(position.code, 0m, "", "需手填或导入");
            }

            var quote = await Market.Fetch(ticker);
            Log.Info("Yahoo 报价查询成功：" + position.code);
            return new QuoteResult(position.code, quote.Price, Store.UtcText(quote.Time), "");
        }
        catch (Exception e)
        {
            Log.Error("报价查询失败：" + position.code, e);
            return new QuoteResult(position.code, 0m, "", e.Message);
        }
        finally
        {
            limit.Release();
        }
    }
}
