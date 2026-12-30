using System.Globalization;
using Serilog;
using Serilog.Core;

namespace JustSchwab.Services;

/// <summary>
/// 诊断日志：每天一个文件，超过 5 MB 另起新文件，只保留最近 30 天。
/// 未调用 Start 时不写任何内容，测试不会碰到真实数据目录。
/// </summary>
internal static class Log
{
    private static Logger? _logger;

    public static void Start(string root)
    {
        _logger = Create(Path.Combine(root, "logs"));
    }

    /// <summary>
    /// 写日志失败由 Serilog 内部处理，不会影响记账。
    /// </summary>
    public static Logger Create(string folder)
    {
        return new LoggerConfiguration()
            .WriteTo.File(
                Path.Combine(folder, "justschwab-.log"),
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} {Level:u4} {Message:lj}{NewLine}{Exception}",
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 5 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                // 默认最多保留 31 个文件，按大小分出的文件会挤掉旧日期，所以只按时间清理。
                retainedFileCountLimit: null,
                retainedFileTimeLimit: TimeSpan.FromDays(30)
            )
            .CreateLogger();
    }

    public static void Info(string message)
    {
        _logger?.Information("{Text:l}", message);
    }

    /// <summary>
    /// 记录警告：操作能继续，但有一部分没做成。
    /// </summary>
    /// <param name="message">日志内容。</param>
    public static void Warn(string message)
    {
        _logger?.Warning("{Text:l}", message);
    }

    public static void Error(string message, Exception e)
    {
        _logger?.Error(e, "{Text:l}", message);
    }

    public static void Close()
    {
        _logger?.Dispose();
        _logger = null;
    }
}
