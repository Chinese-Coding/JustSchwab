using System.Diagnostics;
using JustSchwab.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JustSchwab.Tests;

public sealed class SettingsTests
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
        var service = new SettingsService(folder);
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

    [Theory]
    [InlineData("[backup")]
    [InlineData("[backup]\ninterval_minutes = 0")]
    [InlineData("[backup]\nenabled = true")]
    [InlineData("[backup]\ntimeout_seconds = -1")]
    [InlineData("[appearance]\ntheme = 'other'")]
    public void ProtectsInvalidConfig(string text)
    {
        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        var path = Path.Combine(folder, "config.toml");
        File.WriteAllText(path, text);
        var service = new SettingsService(folder);
        Assert.NotNull(service.Error);
        Assert.False(service.Current.Backup.Enabled);
        Assert.Throws<InvalidDataException>(() => service.Save(new()));
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void MissingFieldsUseDefaultsAndExternalEditsAreProtected()
    {
        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        var path = Path.Combine(folder, "config.toml");
        File.WriteAllText(path, "[backup]\ninterval_minutes = 30");
        var service = new SettingsService(folder);
        Assert.Null(service.Error);
        Assert.Equal(new BackupSettings { IntervalMinutes = 30 }, service.Current.Backup);
        File.WriteAllText(path, "[quotes]\noffline = true");
        Assert.Throws<IOException>(() => service.Save(new()));
        Assert.True(new SettingsService(folder).Current.Quotes.Offline);
    }

    [Fact]
    public void ReschedulesImmediatelyAndRespectsTriggerOptions()
    {
        using var temp = new TempLedger();
        using var store = TestServices.OpenStore(temp.FileName);
        var sent = 0;
        Task SendAsync(string host, string path, CancellationToken token)
        {
            sent++;
            return Task.CompletedTask;
        }

        using (var backup = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, SendAsync))
        {
            backup.Configure(new BackupSettings
            {
                Enabled = true, Host = "test", OnStartup = false, OnChange = false, OnExit = false
            });
            backup.Configure(backup.Options with { IntervalMinutes = 42 });
            var next = backup.NextCheck;
            Assert.InRange(next!.Value, DateTime.Now.AddMinutes(41), DateTime.Now.AddMinutes(43));
            backup.RequestCheck();
            Assert.Equal(next, backup.NextCheck);
        }

        Assert.Equal(0, sent);
        using var reopened = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, SendAsync);
        Assert.InRange(reopened.NextCheck!.Value, DateTime.Now.AddMinutes(41), DateTime.Now.AddMinutes(43));
        reopened.Configure(reopened.Options with { OnChange = true });
        reopened.RequestCheck();
        Assert.InRange(reopened.NextCheck!.Value, DateTime.Now, DateTime.Now.AddSeconds(6));
        reopened.Configure(reopened.Options with { Enabled = false });
        Assert.Null(reopened.NextCheck);
        Assert.Equal("test", reopened.Host);
    }

    [Theory]
    [InlineData("private-user@host: Permission denied (publickey).", "登录认证")]
    [InlineData("Host key verification failed.", "指纹")]
    [InlineData("No such file or directory", "找不到")]
    [InlineData("remote open: Permission denied", "写入")]
    public void CategorizesSftpErrorsWithoutRawOutput(string error, string expected)
    {
        var reason = SftpUpload.DescribeError(error, "");
        Assert.Contains(expected, reason);
        Assert.DoesNotContain("private-user", reason);
    }

    [Fact]
    public async Task ProbeChecksDirectoryAndRemovesTemporaryFileAsync()
    {
        const string Server = "/usr/lib/openssh/sftp-server";
        if (!File.Exists(Server) || !File.Exists("/usr/bin/sftp"))
        {
            return;
        }

        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task ProbeAsync() => SftpUpload.RunAsync(new ProcessStartInfo("/usr/bin/sftp")
            { ArgumentList = { "-D", Server, "-b", "upload.txt" } }, folder, timeout.Token, probe: true);
        var error = await Assert.ThrowsAsync<SftpException>(ProbeAsync);
        Assert.Contains("找不到", error.Message);
        var remote = Directory.CreateDirectory(Path.Combine(folder, "justschwab"));
        await ProbeAsync();
        Assert.Empty(remote.GetFiles());
    }
}
