using System.Diagnostics;
using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JustSchwab.Tests;

/// <summary>只使用临时账本和本地传输，不依赖真实主机或用户密钥。</summary>
public sealed class AutomaticBackupTests
{
    private static readonly Trade Buy = new(new DateOnly(2026, 1, 5), "Buy", "ABC", 1, 10, -1000, "", "手记");

    /// <summary>仅成功的上传写回执，重启后仍能跳过同一份账本，恢复时保留交易和行情。</summary>
    [Fact]
    public async Task UploadsChangedSnapshotsAndRestoresEncryptedLedgerAsync()
    {
        using var temp = new TempLedger();
        using var store = TestServices.OpenStore(temp.FileName);
        store.Save([Buy]);
        var audit = store.GetAuditEntries();
        var uploads = new List<byte[]>();
        Task SendAsync(string host, string directory, CancellationToken token)
        {
            uploads.Add(File.ReadAllBytes(Path.Combine(directory, "snapshot.enc")));
            return Task.CompletedTask;
        }

        using (var backup = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, SendAsync))
        {
            await backup.CheckAsync();
            Assert.Empty(uploads);
            backup.Configure("test-host");
            await backup.CheckAsync();
            Assert.Single(uploads);
            Assert.Equal(audit, store.GetAuditEntries());
        }

        using var reopened = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, SendAsync);
        await reopened.CheckAsync();
        Assert.Single(uploads);
        store.Save([], prices: new() { ["ABC"] = 42 });
        await reopened.CheckAsync();
        Assert.Equal(2, uploads.Count);
        var archive = temp.FileName + ".jsbak";
        File.WriteAllBytes(archive, uploads[1]);
        var restored = "";
        using var target = new TempLedger();
        using var copy = TestServices.OpenStore(target.FileName);
        await reopened.Archive.WithDecryptedSnapshotAsync(archive, path =>
        {
            restored = path;
            Assert.Equal(1, Store.Inspect(path));
            copy.Restore(path);
            return Task.CompletedTask;
        });
        Assert.False(File.Exists(restored));
        Assert.Equal(42, copy.GetLatestPrices()["ABC"]);
        Assert.Equal(store.Load(), copy.Load());
        uploads[1][^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => reopened.Archive.Decrypt(uploads[1]));
        await reopened.CheckAsync(force: true);
        Assert.Equal(3, uploads.Count);
        reopened.Configure("");
        store.SetCategory("ABC", "基金");
        await reopened.CheckAsync();
        Assert.Equal(3, uploads.Count);
    }

    /// <summary>并发请求共享一次上传。失败不写回执，下一次检查会重新发送。</summary>
    [Fact]
    public async Task RetriesFailedUploadWithoutOverlappingAsync()
    {
        using var temp = new TempLedger();
        using var store = TestServices.OpenStore(temp.FileName);
        var attempts = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var backup = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, async (_, _, token) =>
        {
            if (++attempts == 1)
            {
                await release.Task.WaitAsync(token);
                throw new IOException("offline");
            }
        });
        backup.Configure("test-host");
        var first = backup.CheckAsync();
        Assert.Same(first, backup.CheckAsync());
        release.SetResult();
        await first;
        Assert.Contains("失败", backup.Status);
        await backup.CheckAsync();
        Assert.Equal(2, attempts);
        Assert.Contains("成功", backup.Status);
        File.Delete(Path.Combine(Path.GetDirectoryName(temp.FileName)!, BackupArchive.KeyName));
        await backup.CheckAsync();
        Assert.Contains(BackupArchive.KeyName, backup.Status);
        Assert.Equal(2, attempts);
    }

    /// <summary>刚记账就退出也能完成一次上传，禁用后重启不再发送。</summary>
    [Fact]
    public void FlushesOnExitAndHonorsDisabledSetting()
    {
        using var temp = new TempLedger();
        using var store = TestServices.OpenStore(temp.FileName);
        var count = 0;
        Task SendAsync(string host, string directory, CancellationToken token)
        {
            count++;
            return Task.CompletedTask;
        }

        using (var backup = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, SendAsync))
        {
            backup.Configure("test-host");
            store.Save([Buy]);
        }

        Assert.Equal(1, count);
        using (var backup = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, SendAsync))
        {
            backup.Configure("");
        }

        using var disabled = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, SendAsync);
        Assert.Empty(disabled.Host);
    }

    /// <summary>启用后无需点击立即备份，定时任务会自行触发。</summary>
    [Fact]
    public async Task StartsAutomaticallyAsync()
    {
        using var temp = new TempLedger();
        using var store = TestServices.OpenStore(temp.FileName);
        var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var backup = new AutomaticBackup(store, NullLogger<AutomaticBackup>.Instance, (host, _, _) =>
        {
            sent.TrySetResult(host);
            return Task.CompletedTask;
        });
        backup.Configure("test-host");
        Assert.Equal("test-host", await sent.Task.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    /// <summary>主机别名不能包含命令选项和远端路径。</summary>
    [Theory]
    [InlineData("-oProxyCommand=bad")]
    [InlineData("host:/etc")]
    [InlineData("host\nother")]
    public void RejectsInvalidHost(string host)
    {
        Assert.Throws<ArgumentException>(() => BackupSettings.ValidateHost(host));
    }

    /// <summary>本机安装了 OpenSSH 服务程序时，直接走 SFTP 协议验证上传及改名，无须联网。</summary>
    [Fact]
    public async Task PublishesCompleteFileOverLocalSftpAsync()
    {
        const string Server = "/usr/lib/openssh/sftp-server";
        if (!File.Exists(Server) || !File.Exists("/usr/bin/sftp"))
        {
            return;
        }

        using var temp = new TempLedger();
        var folder = Path.GetDirectoryName(temp.FileName)!;
        var remote = Directory.CreateDirectory(Path.Combine(folder, "justschwab"));
        var payload = new byte[] { 1, 2, 3 };
        File.WriteAllBytes(Path.Combine(folder, "snapshot.enc"), payload);
        var start = new ProcessStartInfo("/usr/bin/sftp") { ArgumentList = { "-D", Server, "-b", "upload.txt" } };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await SftpUpload.RunAsync(start, folder, timeout.Token);
        var file = Assert.Single(remote.GetFiles());
        Assert.Equal(".jsbak", file.Extension);
        Assert.Equal(payload, File.ReadAllBytes(file.FullName));
    }
}
