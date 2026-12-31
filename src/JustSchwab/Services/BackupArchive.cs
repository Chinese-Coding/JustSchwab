using System.Security.Cryptography;

namespace JustSchwab.Services;

/// <summary>本地恢复密钥与带版本标识的 AES-GCM 备份文件。密钥不随快照上传。</summary>
internal sealed class BackupArchive(string folder)
{
    private static ReadOnlySpan<byte> Header => "JustSchwab-v1"u8;
    private const int KeySize = 32; // AES-256
    private const int NonceSize = 12;
    private const int TagSize = 16;
    internal const string KeyName = "JustSchwab-backup.key";
    private readonly string _path = Path.Combine(folder, KeyName);

    /// <summary>首次启用时独占创建密钥，重启或重新配置时保留原密钥。</summary>
    public void EnsureKey()
    {
        if (File.Exists(_path))
        {
            ReadKey();
            return;
        }

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var file = new FileStream(_path, options);
        file.Write(RandomNumberGenerator.GetBytes(KeySize));
    }

    /// <summary>缺少密钥时停止备份，避免悄悄更换恢复密钥。</summary>
    public byte[] ReadKey()
    {
        if (!File.Exists(_path) || new FileInfo(_path).Length != KeySize)
        {
            throw new InvalidDataException($"请将原来的 {KeyName} 放回账本目录。");
        }

        return File.ReadAllBytes(_path);
    }

    /// <summary>每次使用独立随机数，将版本标识一并认证。</summary>
    public static byte[] Encrypt(byte[] data, byte[] key)
    {
        var archive = new byte[Header.Length + NonceSize + TagSize + data.Length];
        Header.CopyTo(archive);
        var nonce = archive.AsSpan(Header.Length, NonceSize);
        var tag = archive.AsSpan(Header.Length + NonceSize, TagSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, data, archive.AsSpan(archive.Length - data.Length), tag, Header);
        return archive;
    }

    /// <summary>临时明文仅在核对和恢复期间保留，取消或异常时同样清理。</summary>
    public async Task WithDecryptedSnapshotAsync(string path, Func<string, Task> useSnapshotAsync)
    {
        var folder = Directory.CreateTempSubdirectory("justschwab-restore-");
        try
        {
            var copy = Path.Combine(folder.FullName, "restore.sqlite");
            var encrypted = await File.ReadAllBytesAsync(path);
            await File.WriteAllBytesAsync(copy, Decrypt(encrypted));
            await useSnapshotAsync(copy);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    /// <summary>只有文件通过认证才返回明文，供原有的账本检查及确认恢复流程使用。</summary>
    public byte[] Decrypt(byte[] archive)
    {
        var offset = Header.Length + NonceSize + TagSize;
        if (archive.Length <= offset || !archive.AsSpan().StartsWith(Header))
        {
            throw new InvalidDataException("无法识别加密备份格式。");
        }

        var result = new byte[archive.Length - offset];
        using var aes = new AesGcm(ReadKey(), TagSize);
        try
        {
            aes.Decrypt(archive.AsSpan(Header.Length, NonceSize), archive.AsSpan(offset),
                archive.AsSpan(Header.Length + NonceSize, TagSize), result, Header);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new InvalidDataException("恢复密钥不匹配或备份文件已损坏。");
        }

        return result;
    }
}
