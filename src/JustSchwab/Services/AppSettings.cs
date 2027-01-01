using System.Text.Json.Serialization;
using Tomlyn.Serialization;

namespace JustSchwab.Services;

internal sealed record AppSettings
{
    public AppearanceSettings Appearance { get; init; } = new();
    public QuoteSettings Quotes { get; init; } = new();
    public BackupSettings Backup { get; init; } = new();
}

internal sealed record AppearanceSettings
{
    public string Theme { get; init; } = "system";
}

internal sealed record QuoteSettings
{
    public bool Offline { get; init; }
}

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

    public void Validate()
    {
        if (Enabled || Host.Length > 0)
        {
            SftpUpload.ValidateHost(Host);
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

// Windows 单文件发布会裁剪程序集，预生成配置序列化代码。
[TomlSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[TomlSerializable(typeof(AppSettings))]
internal partial class SettingsContext : TomlSerializerContext;
