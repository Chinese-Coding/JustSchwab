using System.Diagnostics;

namespace JustSchwab.Services;

/// <summary>通过系统 OpenSSH 上传密文。连接参数、私钥与主机指纹由本机 SSH 配置管理。</summary>
internal static class SftpUpload
{
    /// <summary>只接受主机别名，避免把用户输入解释成选项、远程路径或批处理命令。</summary>
    public static void ValidateHost(string host)
    {
        if (host.Length == 0 || !char.IsAsciiLetterOrDigit(host[0]) ||
            host.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
        {
            throw new ArgumentException("请输入 SSH 主机别名，例如 schwab-backup。");
        }
    }

    /// <summary>禁止交互和自动接受未知主机，先上传临时文件，再在同一目录改名发布。</summary>
    public static Task SendAsync(string host, string folder, CancellationToken token)
    {
        ValidateHost(host);
        var start = new ProcessStartInfo("sftp")
        {
            ArgumentList =
            {
                "-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-oConnectTimeout=10",
                "-b", "upload.txt", host
            }
        };
        return RunAsync(start, folder, token);
    }

    /// <summary>批处理只包含固定的相对路径和程序生成的文件名，失败时保留已有版本。</summary>
    internal static async Task RunAsync(ProcessStartInfo start, string folder, CancellationToken token)
    {
        var name = $"JustSchwab-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.jsbak";
        await File.WriteAllTextAsync(Path.Combine(folder, "upload.txt"),
            $"cd justschwab\nput snapshot.enc {name}.part\nrename {name}.part {name}\n", token);
        start.WorkingDirectory = folder;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardError = true;
        start.RedirectStandardOutput = true;
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("无法启动 OpenSSH sftp。");
        var errors = process.StandardError.ReadToEndAsync(token);
        var output = process.StandardOutput.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
            await Task.WhenAll(errors, output);
        }
        catch (OperationCanceledException)
        {
            if (process.HasExited)
            {
                throw;
            }

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(token);

            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new IOException($"SFTP 上传失败（退出码 {process.ExitCode}），请检查 SSH 连接和 justschwab 目录权限。");
        }
    }
}
