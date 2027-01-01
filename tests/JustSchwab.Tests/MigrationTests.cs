using JustSchwab.Migrations;
using JustSchwab.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JustSchwab.Tests;

public sealed class MigrationTests
{
    [Fact]
    public void MigratesPreferencesAndReceiptWithoutChangingRecoveryKey()
    {
        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        string At(string name) => Path.Combine(folder, name);
        File.WriteAllText(At("appearance.txt"), "Dark");
        File.WriteAllText(At("quotes.offline"), "");
        File.WriteAllText(At("backup.host"), "my-backup\n");
        File.WriteAllText(At("backup.receipt"), "my-backup hash");
        new BackupArchive(folder).EnsureKey();
        var key = File.ReadAllBytes(At(BackupArchive.KeyName));
        using var services = Program.BuildServices(temp.FileName, folder);
        var service = services.GetRequiredService<SettingsService>();
        Assert.Null(service.Error);
        Assert.Equal("dark", service.Current.Appearance.Theme);
        Assert.True(service.Current.Quotes.Offline);
        Assert.True(service.Current.Backup.Enabled);
        Assert.Equal("my-backup", service.Current.Backup.Host);
        Assert.Equal("my-backup hash", File.ReadAllText(At("state/backup.receipt")));
        Assert.True(File.Exists(At("state/legacy/backup.host")));
        Assert.False(File.Exists(At("backup.host")));
        Assert.Contains("interval_minutes", File.ReadAllText(At("config.toml")));
        service.Save(service.Current with { Quotes = new() });
        var reopened = new SettingsService(folder);
        Assert.Null(reopened.Error);
        Assert.Equal(service.Current, reopened.Current);
        Assert.False(reopened.Current.Quotes.Offline);
        Assert.Equal(key, File.ReadAllBytes(At(BackupArchive.KeyName)));
    }

    [Fact]
    public void ResumesAfterArchiveFailureWithoutOverwritingUpdatedSettings()
    {
        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        var host = Path.Combine(folder, "backup.host");
        var state = Path.Combine(folder, "state");
        var config = Path.Combine(folder, "config.toml");
        File.WriteAllText(host, "old-host");
        File.WriteAllText(state, "阻止创建归档目录");
        using (var services = Program.BuildServices(temp.FileName, folder))
        {
            var settings = services.GetRequiredService<SettingsService>();
            Assert.NotNull(settings.Error);
            Assert.False(settings.Current.Backup.Enabled);
            Assert.Throws<InvalidDataException>(() => settings.Save(new()));
            Assert.True(File.Exists(config));
            Assert.True(File.Exists(host));
        }

        File.Delete(state);
        const string Updated = "[backup]\nhost = 'new-host'\nenabled = false";
        File.WriteAllText(config, Updated);
        Assert.Null(MigrationRunner.Run(folder, NullLogger.Instance));
        Assert.Null(MigrationRunner.Run(folder, NullLogger.Instance));
        Assert.Equal(Updated, File.ReadAllText(config));
        Assert.False(File.Exists(host));
        Assert.Equal("old-host", File.ReadAllText(Path.Combine(state, "legacy", "backup.host")));
    }

    [Fact]
    public void KeepsExistingReceiptAndArchivedFiles()
    {
        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        var archive = Directory.CreateDirectory(Path.Combine(folder, "state", "legacy"));
        var receipt = Path.Combine(folder, "state", "backup.receipt");
        var previous = Path.Combine(archive.FullName, "appearance.txt");
        File.WriteAllText(receipt, "current");
        File.WriteAllText(Path.Combine(folder, "backup.receipt"), "old");
        File.WriteAllText(previous, "Dark");
        File.WriteAllText(Path.Combine(folder, "appearance.txt"), "Light");
        Assert.Null(MigrationRunner.Run(folder, NullLogger.Instance));
        Assert.Null(MigrationRunner.Run(folder, NullLogger.Instance));
        Assert.Equal("current", File.ReadAllText(receipt));
        Assert.Equal("Dark", File.ReadAllText(previous));
        Assert.Equal(2, archive.GetFiles().Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvalidSettingsLeaveOriginalFilesUntouched(bool existingConfig)
    {
        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        var host = Path.Combine(folder, "backup.host");
        var config = Path.Combine(folder, "config.toml");
        File.WriteAllText(host, existingConfig ? "old-host" : "-bad");
        if (existingConfig)
        {
            File.WriteAllText(config, "[broken");
        }

        Assert.NotNull(MigrationRunner.Run(folder, NullLogger.Instance));
        Assert.True(File.Exists(host));
        Assert.Equal(existingConfig, File.Exists(config));
        if (existingConfig)
        {
            Assert.Equal("[broken", File.ReadAllText(config));
        }
    }
}
