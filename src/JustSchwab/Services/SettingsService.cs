using System.Text.Json.Serialization;
using JustSchwab.Models;
using Tomlyn;
using Tomlyn.Serialization;

namespace JustSchwab.Services;

/// <summary>一个账本目录共享一份配置。读取失败时允许打开账本，但禁止覆盖原文件。</summary>
internal sealed class SettingsService
{
    private readonly string _path;
    private string? _original;
    public AppSettings Current { get; private set; } = new();
    public string? Error { get; }
    public string ReceiptPath { get; }

    internal const string FileName = "config.toml";
    internal static string GetReceiptPath(string folder) => Path.Combine(folder, "state", "backup.receipt");

    public SettingsService(string folder, string? startupError = null)
    {
        _path = Path.Combine(folder, FileName);
        ReceiptPath = GetReceiptPath(folder);
        if (startupError != null)
        {
            Error = startupError;
            return;
        }

        try
        {
            if (File.Exists(_path))
            {
                _original = File.ReadAllText(_path);
                Current = Parse(_original);
            }
            else
            {
                Save(new AppSettings());
            }
        }
        catch (Exception e)
        {
            Error = $"无法加载 config.toml。请检查账本目录并重启，当前暂停自动备份和设置保存。\n{e.Message}";
        }
    }

    internal static AppSettings Parse(string text)
    {
        var settings = TomlSerializer.Deserialize(text, SettingsContext.Default.AppSettings)
            ?? throw new InvalidDataException("配置为空。");
        Validate(settings);
        return settings;
    }

    private static void Validate(AppSettings settings)
    {
        if (settings.Appearance.Theme is not ("light" or "dark" or "system"))
        {
            throw new ArgumentException("appearance.theme 应为 system、light 或 dark。");
        }

        settings.Backup.Validate();
    }

    public void Save(AppSettings settings)
    {
        if (Error != null)
        {
            throw new InvalidDataException(Error);
        }

        if (_original != null && File.ReadAllText(_path) != _original)
        {
            throw new IOException("config.toml 已被修改，请重启程序加载更改。");
        }

        _original = Write(_path, settings, overwrite: _original != null);
        Current = settings;
    }

    internal static string Write(string path, AppSettings settings, bool overwrite)
    {
        Validate(settings);
        var text = TomlSerializer.Serialize(settings, SettingsContext.Default.AppSettings);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite);
        return text;
    }
}

// Windows 单文件发布会裁剪程序集，预生成配置序列化代码。
[TomlSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[TomlSerializable(typeof(AppSettings))]
internal partial class SettingsContext : TomlSerializerContext;
