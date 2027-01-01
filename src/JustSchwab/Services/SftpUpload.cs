using System.Diagnostics;

namespace JustSchwab.Services;

/// <summary>通过系统 OpenSSH 上传密文。连接参数、私钥与主机指纹由本机 SSH 配置管理。</summary>
internal static class SftpUpload
{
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

    /// <summary>禁止交互和自动接受未知主机，先上传临时文件，再在同一目录改名发布。</summary>
    private static ProcessStartInfo CreateStart(string host)
    {
        ValidateHost(host);
        return new ProcessStartInfo("sftp")
        {
            ArgumentList =
            {
                "-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-oConnectTimeout=10",
                "-b", "upload.txt", host
            }
        };
    }

    public static Task SendAsync(string host, string folder, CancellationToken token) =>
        RunAsync(CreateStart(host), folder, token);

    public static async Task TestAsync(string host, CancellationToken token)
    {
        var start = CreateStart(host);
        var folder = Directory.CreateTempSubdirectory("justschwab-test-");
        try
        {
            await RunAsync(start, folder.FullName, token, probe: true);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    /// <summary>批处理只包含固定的相对路径和程序生成的文件名，失败时保留已有版本。</summary>
    internal static async Task RunAsync(
        ProcessStartInfo start, string folder, CancellationToken token, bool probe = false
    )
    {
        var name = probe
            ? $"JustSchwab-test-{Guid.NewGuid():N}.tmp"
            : $"JustSchwab-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.jsbak";
        if (probe)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "snapshot.enc"), [], token);
        }

        var commands = $"cd justschwab\nput snapshot.enc {name}.part\nrename {name}.part {name}\n";
        await File.WriteAllTextAsync(Path.Combine(folder, "upload.txt"),
            probe ? commands + $"rm {name}\n" : commands, token);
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
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        if (process.ExitCode != 0)
        {
            var reason = DescribeError(await errors, await output);
            throw new SftpException($"SFTP 失败（退出码 {process.ExitCode}）。{reason}");
        }
    }

    /// <summary> 解析错误原因. 只返回固定提示，避免将用户名、地址、路径或服务端原始输出写入日志。</summary>
    internal static string DescribeError(string error, string output)
    {
        if (Has("host key verification failed") || Has("host identification has changed"))
        {
            return "服务器指纹未知或已变更，请核实指纹并检查 known_hosts。";
        }

        if (Has("permission denied (") || Has("authentication failed") || Has("no more authentication methods"))
        {
            return "登录认证失败，请检查 SSH 配置中的 User、IdentityFile 和 SSH 代理。";
        }

        if (Has("could not resolve hostname"))
        {
            return "无法解析主机，请检查 SSH 别名和网络。";
        }

        if (Has("connection refused") || Has("timed out") || Has("unreachable"))
        {
            return "无法连接服务器，请检查网络、SSH 地址和端口。";
        }

        if (Has("subsystem request failed"))
        {
            return "服务器未启用 SFTP 子系统。";
        }

        if (output.Contains("rm JustSchwab-test-"))
        {
            return "上传和改名成功，但无法删除测试文件，请检查删除权限。";
        }

        if (output.Contains("rename "))
        {
            return "远端文件改名失败，请检查 justschwab 目录权限。";
        }

        if (Has("no such file") || Has("not a directory") || Has("couldn't stat remote"))
        {
            return "找不到远端登录目录下的 justschwab 文件夹，请确认目录存在并可访问。";
        }

        if (Has("permission denied"))
        {
            return "远端 justschwab 目录访问或写入被拒绝，请检查权限。";
        }

        if (Has("no space") || Has("quota"))
        {
            return "远端空间或配额不足。";
        }

        return "请检查 SSH 连接、SFTP 服务和 justschwab 目录权限。";
        bool Has(string value) => error.Contains(value, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class SftpException(string message) : IOException(message);
