using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Security;

public sealed class AesFileCredentialBackend : ICredentialBackend
{
    private readonly string _directory;
    private readonly string _credentialPath;
    private readonly string _keyPath;

    public AesFileCredentialBackend(string directory)
    {
        _directory = directory;
        _credentialPath = Path.Combine(directory, "credential.aes");
        _keyPath = Path.Combine(directory, "key.bin");
    }

    public string Name => "AES-256-GCM（本地文件）";

    public bool IsAvailable => true;

    public Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_credentialPath))
        {
            return Task.FromResult<byte[]?>(null);
        }

        var key = ReadKey();
        var payload = File.ReadAllBytes(_credentialPath);
        return Task.FromResult<byte[]?>(CredentialProtector.Decrypt(payload, key));
    }

    public Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_directory);
        var key = EnsureKey();
        var encrypted = CredentialProtector.Encrypt(payload, key);
        WriteAtomicFile(_credentialPath, encrypted);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(_credentialPath))
        {
            File.Delete(_credentialPath);
        }

        if (File.Exists(_keyPath))
        {
            File.Delete(_keyPath);
        }

        return Task.CompletedTask;
    }

    private byte[] EnsureKey()
    {
        if (File.Exists(_keyPath))
        {
            var existing = File.ReadAllBytes(_keyPath);
            if (existing.Length == CredentialProtector.KeySize)
            {
                return existing;
            }
        }

        var key = CredentialProtector.GenerateKey();
        WriteAtomicFile(_keyPath, key);
        return key;
    }

    private static void WriteAtomicFile(string targetPath, byte[] bytes)
    {
        var temporaryPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            RestrictToOwner(temporaryPath);
            File.Move(temporaryPath, targetPath, overwrite: true);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null && File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private byte[] ReadKey()
    {
        if (!File.Exists(_keyPath))
        {
            throw new BiliException(BiliErrorKind.Credential, "本地加密密钥文件缺失，无法解密登录凭证。");
        }

        var key = File.ReadAllBytes(_keyPath);
        if (key.Length != CredentialProtector.KeySize)
        {
            throw new BiliException(BiliErrorKind.Credential, "本地加密密钥文件已损坏。");
        }

        return key;
    }

    private static void RestrictToOwner(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (IOException)
        {
            // 某些文件系统不支持 POSIX 权限，忽略
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }
}