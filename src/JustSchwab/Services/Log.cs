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
    // 限制单文件大小，保留近一个月的排障记录。
    private const int MaxFileBytes = 5 * 1024 * 1024;
    private const int RetentionDays = 30;
    private static Logger? _logger;

    /// <summary>在应用数据目录下开启诊断日志。</summary>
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
                fileSizeLimitBytes: MaxFileBytes,
                rollOnFileSizeLimit: true,
                // 默认最多保留 31 个文件，按大小分出的文件会挤掉旧日期，所以只按时间清理。
                retainedFileCountLimit: null,
                retainedFileTimeLimit: TimeSpan.FromDays(RetentionDays)
            )
            .CreateLogger();
    }

    /// <summary>记录操作结果。</summary>
    public static void WriteInformation(string message)
    {
        _logger?.Information("{Text:l}", message);
    }

    /// <summary>
    /// 记录警告：操作能继续，但有一部分没做成。
    /// </summary>
    /// <param name="message">日志内容。</param>
    public static void WriteWarning(string message)
    {
        _logger?.Warning("{Text:l}", message);
    }

    /// <summary>记录异常及其发生的操作。</summary>
    public static void WriteError(string message, Exception e)
    {
        // 解析器和 HTTP 库的异常消息可能回显原始输入或请求头。
        _logger?.Error("{Text:l} ({Reason:l})\n{Stack:l}", message, GetErrorReason(e), e.StackTrace);
    }

    /// <summary>用异常类型和状态码说明失败原因，原始消息留给本地界面。</summary>
    internal static string GetErrorReason(Exception error)
    {
        return error switch
        {
            HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
            HttpRequestException http => $"HTTP {http.HttpRequestError}",
            Microsoft.Data.Sqlite.SqliteException sql => $"SQLite {sql.SqliteExtendedErrorCode}",
            OperationCanceledException => "操作取消或超时",
            { InnerException: { } cause } => error.GetType().Name + " / " + GetErrorReason(cause),
            _ => error.GetType().Name
        };
    }

    /// <summary>刷新并关闭日志文件。</summary>
    public static void Close()
    {
        _logger?.Dispose();
        _logger = null;
    }
}
