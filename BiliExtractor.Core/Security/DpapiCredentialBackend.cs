using System.Security.Cryptography;
using System.Text;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Security;

public sealed class DpapiCredentialBackend : ICredentialBackend
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BiliExtractor.Credential.v1");

    private readonly string _filePath;

    public DpapiCredentialBackend(string directory)
    {
        _filePath = Path.Combine(directory, "credential.dpapi");
    }

    public string Name => "Windows DPAPI";

    public bool IsAvailable => OperatingSystem.IsWindows();

    public Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_filePath))
        {
            return Task.FromResult<byte[]?>(null);
        }

        try
        {
            var protectedBytes = File.ReadAllBytes(_filePath);
            var plain = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Task.FromResult<byte[]?>(plain);
        }
        catch (CryptographicException ex)
        {
            throw new BiliException(
                BiliErrorKind.Credential,
                "DPAPI 凭证解密失败，可能已被其他 Windows 账户加密。",
                null,
                ex);
        }
    }

    public Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new BiliException(BiliErrorKind.Storage, "当前平台不支持 Windows DPAPI。");
        }

        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var protectedBytes = ProtectedData.Protect(payload, Entropy, DataProtectionScope.CurrentUser);
        var temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, protectedBytes);
            File.Move(temporaryPath, _filePath, overwrite: true);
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

        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }

        return Task.CompletedTask;
    }
}