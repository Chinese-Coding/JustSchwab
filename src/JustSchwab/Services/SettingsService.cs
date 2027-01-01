using Tomlyn;

namespace JustSchwab.Services;

/// <summary>一个账本目录共享一份配置。读取失败时允许打开账本，但禁止覆盖原文件。</summary>
internal sealed class SettingsService
{
    private readonly string _path;
    private string? _original;
    public AppSettings Current { get; private set; } = new();
    public string? Error { get; }
    public string ReceiptPath { get; }

    public SettingsService(string folder)
    {
        _path = Path.Combine(folder, "config.toml");
        ReceiptPath = Path.Combine(folder, "state", "backup.receipt");
        try
        {
            if (File.Exists(_path))
            {
                _original = File.ReadAllText(_path);
                var settings = TomlSerializer.Deserialize(_original, SettingsContext.Default.AppSettings)
                    ?? throw new InvalidDataException("配置为空。");
                Validate(settings);
                Current = settings;
            }
            else
            {
                var theme = ReadLegacy("appearance.txt").ToLowerInvariant();
                var host = ReadLegacy("backup.host");
                Save(new AppSettings
                {
                    Appearance = new() { Theme = theme is "light" or "dark" ? theme : "system" },
                    Quotes = new() { Offline = File.Exists(Path.Combine(folder, "quotes.offline")) },
                    Backup = new() { Host = host, Enabled = host.Length > 0 }
                });
                foreach (var name in new[] { "appearance.txt", "quotes.offline", "backup.host" })
                {
                    var source = Path.Combine(folder, name);
                    if (File.Exists(source))
                    {
                        var legacy = Directory.CreateDirectory(Path.Combine(folder, "state", "legacy"));
                        File.Move(source, Path.Combine(legacy.FullName, name), true);
                    }
                }
            }

            var receipt = Path.Combine(folder, "backup.receipt");
            if (File.Exists(receipt) && !File.Exists(ReceiptPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ReceiptPath)!);
                File.Move(receipt, ReceiptPath);
            }
        }
        catch (Exception e)
        {
            Current = new();
            Error = $"无法加载 config.toml 或迁移旧设置。请检查账本目录并重启，当前暂停自动备份和设置保存。\n{e.Message}";
        }

        string ReadLegacy(string name)
        {
            var path = Path.Combine(folder, name);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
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

        Validate(settings);
        if (_original != null && File.ReadAllText(_path) != _original)
        {
            throw new IOException("config.toml 已被修改，请重启程序加载更改。");
        }

        var text = TomlSerializer.Serialize(settings, SettingsContext.Default.AppSettings);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, _path, overwrite: _original != null);
        _original = text;
        Current = settings;
    }
}
