using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Migrations;

/// <summary>将独立的偏好文件迁入 TOML，将旧回执移入状态目录。每次启动可继续未完成的归档。</summary>
internal static class LegacySettingsMigration
{
    public static bool Run(string folder)
    {
        // 老配置文件路径
        var theme = Path.Combine(folder, "appearance.txt");
        var offline = Path.Combine(folder, "quotes.offline");
        var host = Path.Combine(folder, "backup.host");
        var receipt = Path.Combine(folder, "backup.receipt");

        var destination = SettingsService.GetReceiptPath(folder);
        var moveReceipt = File.Exists(receipt) && !File.Exists(destination);
        var hasPreferences = File.Exists(theme) || File.Exists(offline) || File.Exists(host);
        if (!hasPreferences && !moveReceipt)
        {
            return false;
        }

        var config = Path.Combine(folder, SettingsService.FileName);
        if (File.Exists(config))
        {
            // 已经写入过的新配置优先。无法读取时保留原始文件供修复。
            SettingsService.Parse(File.ReadAllText(config));
        }
        else if (hasPreferences)
        {
            var mode = Read(theme).ToLowerInvariant();
            var alias = Read(host);
            var settings = new AppSettings
            {
                Appearance = new() { Theme = mode is "light" or "dark" ? mode : "system" },
                Quotes = new() { Offline = File.Exists(offline) },
                Backup = new() { Host = alias, Enabled = alias.Length > 0 }
            };
            SettingsService.Write(config, settings, overwrite: false);
        }

        if (hasPreferences)
        {
            var archive = Directory.CreateDirectory(Path.Combine(folder, "state", "legacy"));
            foreach (var source in new[] { theme, offline, host })
            {
                if (File.Exists(source))
                {
                    var target = Path.Combine(archive.FullName, Path.GetFileName(source));
                    // 旧版再次运行可能重新生成同名文件，保留两份。
                    File.Move(source, File.Exists(target) ? $"{target}.{Guid.NewGuid():N}" : target);
                }
            }
        }

        if (moveReceipt)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(receipt, destination);
        }

        return true;
    }

    private static string Read(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : "";
}
