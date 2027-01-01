using System.Security.Cryptography;
using JustSchwab.Data;
using JustSchwab.Models;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Services;

/// <summary>桌面端单向备份。短时间的连续修改合并上传，失败时下次定时检查重试。</summary>
internal sealed class AutomaticBackup : IDisposable
{
    private readonly Store _store;
    private readonly ILogger<AutomaticBackup> _logger;
    private readonly Func<string, string, CancellationToken, Task> _sendAsync;
    private readonly SettingsService _settings;
    private readonly string _receipt;
    private readonly Timer _timer;
    // gate 是一个线程同步锁，用于避免多个线程同时修改自动备份服务的内部状态
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task _running = Task.CompletedTask;
    private bool _disposed;


    public BackupArchive Archive { get; }
    public BackupSettings Options => _settings.Current.Backup;
    public string Host => Options.Host;
    private DateTime? _periodic;
    private DateTime? _change;
    private DateTime? NextUtc => _change < _periodic ? _change : _periodic;

    public DateTime? NextCheck
    {
        get
        {
            lock (_gate)
            {
                return NextUtc?.ToLocalTime();
            }
        }
    }

    public DateTime? LastSuccess => File.Exists(_receipt) ? File.GetLastWriteTime(_receipt) : null;
    private volatile string _status = "未启用";
    public event Action<string, bool>? StatusChanged;
    public string Status => _status;

    /// <summary>通知设置窗口和主窗口，失败时显示常驻提醒。</summary>
    private void SetStatus(string message, bool failed = false)
    {
        _status = message;
        StatusChanged?.Invoke(message, failed);
    }

    /// <summary>仅在用户明确配置过主机的账本目录中启动自动备份。</summary>
    public AutomaticBackup(
        Store store,
        ILogger<AutomaticBackup> logger,
        Func<string, string, CancellationToken, Task>? sendAsync = null,
        SettingsService? settings = null
    )
    {
        _store = store;
        _logger = logger;
        _sendAsync = sendAsync ?? SftpUpload.SendAsync;
        var folder = Path.GetDirectoryName(Path.GetFullPath(store.DataSource))!;
        Archive = new BackupArchive(folder);
        _settings = settings ?? new SettingsService(folder);
        _receipt = _settings.ReceiptPath;
        _timer = new Timer(_ => OnTimer());
        if (_settings.Error != null)
        {
            SetStatus(_settings.Error, true);
        }
        else if (Options.Enabled)
        {
            Schedule(Options.OnStartup);
        }
    }

    public void Configure(string host) => Configure(Options with { Host = host, Enabled = host.Length > 0 });

    public void Configure(BackupSettings options)
    {
        lock (_gate)
        {
            if (!_running.IsCompleted)
            {
                throw new InvalidOperationException("正在备份，请稍后再修改设置。");
            }

            if (_settings.Error != null)
            {
                throw new InvalidDataException(_settings.Error);
            }

            options.Validate();
            if (options.Enabled)
            {
                if (Options.Enabled || File.Exists(_receipt))
                {
                    Archive.ReadKey();
                }
                else
                {
                    Archive.EnsureKey();
                }
            }

            var firstCheck = !Options.Enabled || Host != options.Host;
            _settings.Save(_settings.Current with { Backup = options });
            Schedule(firstCheck);
            _logger.LogInformation("自动备份已{State}", options.Enabled ? "启用" : "关闭");
        }
    }

    // 启动或首次启用后预留 5 秒。后续修改合并等待，不能推迟定时检查。
    private void Schedule(bool firstCheck)
    {
        _change = null;
        _periodic = !Options.Enabled
            ? null
            : firstCheck
                ? DateTime.UtcNow.AddSeconds(5)
                : DateTime.UtcNow.AddMinutes(Options.IntervalMinutes);
        ArmTimer();
        SetStatus(Options.Enabled ? "等待下次检查" : "未启用");
    }

    public void RequestCheck()
    {
        lock (_gate)
        {
            if (Options is { Enabled: true, OnChange: true } && !_disposed)
            {
                _change = DateTime.UtcNow.AddSeconds(Options.ChangeDelaySeconds);
                ArmTimer();
            }
        }
    }

    private void ArmTimer()
    {
        if (NextUtc is not { } next)
        {
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        var due = next - DateTime.UtcNow;
        _timer.Change(due <= TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer()
    {
        lock (_gate)
        {
            if (_disposed || !Options.Enabled)
            {
                return;
            }

            var now = DateTime.UtcNow;
            if (_periodic <= now || _change <= now)
            {
                // 变更可能发生在上一份快照生成之后，等当前上传完成再检查。
                if (!_running.IsCompleted)
                {
                    _timer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
                    return;
                }

                _periodic = now.AddMinutes(Options.IntervalMinutes);
                _change = null;
                _ = CheckAsync();
            }

            ArmTimer();
        }
    }

    /// <summary>定时和手动共用同一任务，手动备份可以重新上传内容相同的快照。</summary>
    public Task CheckAsync(bool force = false)
    {
        lock (_gate)
        {
            if (!_disposed && Options.Enabled && _running.IsCompleted)
            {
                SetStatus("正在备份…");
                _running = Task.Run(() => UploadAsync(force));
            }

            return _running;
        }
    }

    /// <summary>只有远端改名成功后才记录回执。摘要同时绑定密钥、账本内容和目标主机。</summary>
    private async Task UploadAsync(bool force)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(Options.TimeoutSeconds));
            var folder = Directory.CreateTempSubdirectory("justschwab-");
            try
            {
                var key = Archive.ReadKey();
                var path = Path.Combine(folder.FullName, "snapshot.sqlite");
                _store.CreateSnapshot(path);
                var data = await File.ReadAllBytesAsync(path, timeout.Token);
                File.Delete(path);
                var digest = Convert.ToHexString(HMACSHA256.HashData(key, data));
                var receipt = Host + " " + digest;
                if (!force && File.Exists(_receipt) && await File.ReadAllTextAsync(_receipt, timeout.Token) == receipt)
                {
                    SetStatus($"账本未变化，上次上传 {File.GetLastWriteTime(_receipt):yyyy-MM-dd HH:mm:ss}");
                    return;
                }

                var encrypted = BackupArchive.Encrypt(data, key);
                await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "snapshot.enc"), encrypted, timeout.Token);
                await _sendAsync(Host, folder.FullName, timeout.Token);
                _logger.LogInformation("自动备份上传成功");
                Directory.CreateDirectory(Path.GetDirectoryName(_receipt)!);
                await File.WriteAllTextAsync(_receipt + ".tmp", receipt, timeout.Token);
                File.Move(_receipt + ".tmp", _receipt, true);
                SetStatus($"备份成功 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            }
            finally
            {
                folder.Delete(true);
            }
        }
        catch (Exception e)
        {
            _logger.LogFailure("自动备份失败", e);
            SetStatus(e switch
            {
                OperationCanceledException => "备份超时或取消",
                System.ComponentModel.Win32Exception => "无法启动 sftp，请安装 OpenSSH 客户端",
                InvalidDataException or IOException => $"备份失败：{e.Message}",
                _ => $"备份失败：{LoggerExtensions.GetErrorReason(e)}"
            }, true);
        }
    }

    /// <summary>正常退出时再检查一次，网络不通时限制等待时间，下次启动继续重试。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer.Dispose();
        }

        _shutdown.CancelAfter(TimeSpan.FromSeconds(Options.ExitTimeoutSeconds));
        _running.GetAwaiter().GetResult();
        if (Options is { Enabled: true, OnExit: true } && !_shutdown.IsCancellationRequested)
        {
            Task.Run(() => UploadAsync(false)).GetAwaiter().GetResult();
        }

        _shutdown.Dispose();
    }
}
