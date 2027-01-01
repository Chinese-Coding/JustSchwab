using Microsoft.Extensions.Logging;

namespace JustSchwab.Services;

internal static class LoggerExtensions
{
    /// <summary>只记录操作、失败原因和调用栈，避免异常消息泄露原始输入或请求头。</summary>
    public static void LogFailure(this ILogger logger, string operation, Exception error)
    {
        if (logger.IsEnabled(LogLevel.Error))
        {
            logger.LogError("{Operation} ({Reason})\n{Stack}", operation, GetErrorReason(error), error.StackTrace);
        }
    }

    /// <summary>用异常类型和状态码说明失败原因，原始消息留给本地界面。</summary>
    internal static string GetErrorReason(Exception error)
    {
        return error switch
        {
            SftpException sftp => sftp.Message,
            HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
            HttpRequestException http => $"HTTP {http.HttpRequestError}",
            Microsoft.Data.Sqlite.SqliteException sql => $"SQLite {sql.SqliteExtendedErrorCode}",
            OperationCanceledException => "操作取消或超时",
            { InnerException: { } cause } => error.GetType().Name + " / " + GetErrorReason(cause),
            _ => error.GetType().Name
        };
    }
}
