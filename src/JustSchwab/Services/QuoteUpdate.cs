using JustSchwab.Data;
using JustSchwab.Models;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Services;

/// <summary>
/// 批量查询持仓报价，不涉及界面。
/// </summary>
internal sealed class QuoteUpdate(ILogger<QuoteUpdate> logger)
{
    /// <summary>同时查询的代码数。Yahoo 没有公开限额，取小值避免被限流。</summary>
    private const int MaxParallel = 3;

    /// <summary>
    /// 并发查询报价，单个代码失败不影响其他代码。
    /// </summary>
    /// <param name="holdings">要查询的持仓。</param>
    /// <returns>可写入的报价和未更新的持仓。</returns>
    public async Task<QuoteUpdateResult> FetchAllAsync(IReadOnlyList<Position> holdings)
    {
        using var limit = new SemaphoreSlim(MaxParallel);
        var requests = holdings.Select(position => FetchOneAsync(position, limit));
        var results = await Task.WhenAll(requests);
        return Collect(results);
    }

    /// <summary>按账本代码配对报价和时间，单独保留失败信息。</summary>
    internal static QuoteUpdateResult Collect(IEnumerable<QuoteResult> results)
    {
        var batch = new QuoteUpdateResult([], [], []);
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
    private async Task<QuoteResult> FetchOneAsync(Position position, SemaphoreSlim limit)
    {
        await limit.WaitAsync();
        try
        {
            var ticker = Market.GetTickerSymbol(position.Kind, position.Symbol);
            if (ticker == null)
            {
                return new QuoteResult(position.Symbol, 0m, "", "需手填或导入");
            }

            var (price, time) = await Market.FetchQuoteAsync(ticker);
            logger.LogInformation("Yahoo 报价查询成功：{Symbol}", position.Symbol);
            return new QuoteResult(position.Symbol, price, Store.FormatUtcTime(time), "");
        }
        catch (Exception e)
        {
            logger.LogFailure($"报价查询失败：{position.Symbol}", e);
            return new QuoteResult(position.Symbol, 0m, "", e.Message);
        }
        finally
        {
            limit.Release();
        }
    }
}
