using System.Security.Cryptography;
using System.Text.Json;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Security;

public interface ICredentialStore
{
    string? ActiveBackend { get; }

    string? LastError { get; }

    Task<BiliCredential?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(BiliCredential credential, CancellationToken cancellationToken = default);

    Task DeleteAsync(CancellationToken cancellationToken = default);
}

public sealed class SecureCredentialStore : ICredentialStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IReadOnlyList<ICredentialBackend> _backends;

    public SecureCredentialStore(IEnumerable<ICredentialBackend> backends)
    {
        _backends = backends.ToList();
    }

    public string? ActiveBackend { get; private set; }

    public string? LastError { get; private set; }

    public static SecureCredentialStore CreateDefault(string? appDataDirectory = null)
    {
        var directory = appDataDirectory ?? DefaultDirectory();
        var runner = new ProcessRunner();
        var backends = new List<ICredentialBackend>();

        if (OperatingSystem.IsWindows())
        {
            backends.Add(new DpapiCredentialBackend(directory));
        }

        if (OperatingSystem.IsMacOS())
        {
            backends.Add(new KeychainCredentialBackend(runner));
        }

        if (OperatingSystem.IsLinux())
        {
            backends.Add(new SecretServiceCredentialBackend(runner));
        }

        backends.Add(new AesFileCredentialBackend(directory));
        return new SecureCredentialStore(backends);
    }

    public async Task<BiliCredential?> LoadAsync(CancellationToken cancellationToken = default)
    {
        LastError = null;

        BiliCredential? newest = null;
        string? newestBackend = null;

        foreach (var backend in _backends)
        {
            if (!backend.IsAvailable)
            {
                continue;
            }

            try
            {
                var payload = await backend.LoadAsync(cancellationToken).ConfigureAwait(false);
                if (payload is null)
                {
                    continue;
                }

                BiliCredential? credential;
                try
                {
                    credential = JsonSerializer.Deserialize<BiliCredential>(payload, JsonOptions);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(payload);
                }

                if (credential?.HasSession != true)
                {
                    continue;
                }

                if (newest is null || credential.SavedAt > newest.SavedAt)
                {
                    newest = credential;
                    newestBackend = backend.Name;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LastError = $"{backend.Name}：{ex.Message}";
            }
        }

        if (newest is not null)
        {
            ActiveBackend = newestBackend;
        }

        return newest;
    }

    public async Task SaveAsync(BiliCredential credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (!credential.HasSession)
        {
            throw new BiliException(BiliErrorKind.Credential, "SESSDATA 为空，无法保存登录凭证。");
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(credential, JsonOptions);
        var errors = new List<string>();

        try
        {
            foreach (var backend in _backends)
            {
                if (!backend.IsAvailable)
                {
                    continue;
                }

                try
                {
                    await backend.SaveAsync(payload, cancellationToken).ConfigureAwait(false);
                    ActiveBackend = backend.Name;
                    LastError = null;
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{backend.Name}：{ex.Message}");
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }

        LastError = errors.Count > 0 ? string.Join("；", errors) : "没有可用的凭证存储后端。";
        throw new BiliException(BiliErrorKind.Storage, $"无法安全保存登录凭证。{LastError}");
    }

    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        LastError = null;
        var errors = new List<string>();

        foreach (var backend in _backends)
        {
            if (!backend.IsAvailable)
            {
                continue;
            }

            try
            {
                await backend.DeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{backend.Name}：{ex.Message}");
            }
        }

        ActiveBackend = null;

        if (errors.Count > 0)
        {
            LastError = string.Join("；", errors);
            throw new BiliException(
                BiliErrorKind.Storage,
                $"无法完全删除本地登录凭证。{LastError}");
        }
    }

    private static string DefaultDirectory()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            root = Path.Combine(home, ".local", "share");
        }

        return Path.Combine(root, "BiliExtractor");
    }
}