namespace JustSchwab.Models;

/// <summary>账本的应用配置。</summary>
internal sealed record AppSettings
{
    public AppearanceSettings Appearance { get; init; } = new();
    public QuoteSettings Quotes { get; init; } = new();
    public BackupSettings Backup { get; init; } = new();
}

/// <summary>界面外观设置。</summary>
internal sealed record AppearanceSettings
{
    public string Theme { get; init; } = "system";
}

/// <summary>行情查询设置。</summary>
internal sealed record QuoteSettings
{
    public bool Offline { get; init; }
}

/// <summary>自动备份的目标、触发条件和超时设置。</summary>
internal sealed record BackupSettings
{
    public bool Enabled { get; init; }
    public string Host { get; init; } = "";
    public int IntervalMinutes { get; init; } = 5;
    public bool OnStartup { get; init; } = true;
    public bool OnExit { get; init; } = true;
    public bool OnChange { get; init; } = true;
    public int ChangeDelaySeconds { get; init; } = 5;
    public int TimeoutSeconds { get; init; } = 120;
    public int ExitTimeoutSeconds { get; init; } = 5;

    /// <summary>只接受主机别名，避免把用户输入解释成选项、远程路径或批处理命令。</summary>
    public static void ValidateHost(string host)
    {
        if (host.Length == 0 || !char.IsAsciiLetterOrDigit(host[0]) ||
            host.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
           )
        {
            throw new ArgumentException("请输入 SSH 主机别名，例如 schwab-backup。");
        }
    }

    /// <summary>校验备份目标、调度间隔和超时范围。</summary>
    public void Validate()
    {
        if (Enabled || Host.Length > 0)
        {
            ValidateHost(Host);
        }

        if (IntervalMinutes is < 1 or > 10080)
        {
            throw new ArgumentException("备份间隔须为 1 至 10080 分钟。");
        }

        if (ChangeDelaySeconds is < 0 or > 3600
            || TimeoutSeconds is < 1 or > 3600
            || ExitTimeoutSeconds is < 1 or > 300
           )
        {
            throw new ArgumentException("合并等待须为 0–3600 秒，上传超时 1–3600 秒，退出超时 1–300 秒。");
        }
    }
}
