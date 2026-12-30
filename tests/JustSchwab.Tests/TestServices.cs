using JustSchwab.Data;
using JustSchwab.Services;
using JustSchwab.Views;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustSchwab.Tests;

/// <summary>使用空日志器创建测试对象，避免写入应用的日志目录。</summary>
internal static class TestServices
{
    public static Store OpenStore(string path) => new(path, NullLogger<Store>.Instance);

    public static MainWindow CreateWindow(Store store, Func<DateOnly>? today = null,
        Func<string, DateOnly, DateOnly, Task<Dictionary<DateOnly, decimal>>>? history = null) =>
        new(store, NullLogger<MainWindow>.Instance, new QuoteUpdate(NullLogger<QuoteUpdate>.Instance),
            new HistoryFill(NullLogger<HistoryFill>.Instance), false, today, history);
}
