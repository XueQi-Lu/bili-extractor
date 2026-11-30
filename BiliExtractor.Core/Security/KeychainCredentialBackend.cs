using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Security;

public sealed class KeychainCredentialBackend : ICredentialBackend
{
    private const string SecurityBinary = "/usr/bin/security";
    private const string Service = "com.ailciat.bili-extractor";
    private const string Account = "bilibili";

    private readonly IProcessRunner _runner;

    public KeychainCredentialBackend(IProcessRunner runner)
    {
        _runner = runner;
    }

    public string Name => "macOS Keychain";

    public bool IsAvailable => OperatingSystem.IsMacOS() && File.Exists(SecurityBinary);

    public async Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            SecurityBinary,
            new[] { "find-generic-password", "-a", Account, "-s", Service, "-w" },
            null,
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode == 44)
        {
            return null;
        }

        if (result.ExitCode != 0)
        {
            throw new BiliException(
                BiliErrorKind.Credential,
                $"读取 macOS Keychain 失败：{Clean(result.StandardError)}");
        }

        var text = result.StandardOutput.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException ex)
        {
            throw new BiliException(BiliErrorKind.Credential, "Keychain 中的凭证数据已损坏。", null, ex);
        }
    }

    public async Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            SecurityBinary,
            new[]
            {
                "add-generic-password",
                "-a", Account,
                "-s", Service,
                "-w", Convert.ToBase64String(payload),
                "-U",
            },
            null,
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new BiliException(
                BiliErrorKind.Storage,
                $"写入 macOS Keychain 失败：{Clean(result.StandardError)}");
        }
    }

    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            SecurityBinary,
            new[] { "delete-generic-password", "-a", Account, "-s", Service },
            null,
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode is not (0 or 44))
        {
            throw new BiliException(
                BiliErrorKind.Storage,
                $"删除 macOS Keychain 凭证失败：{Clean(result.StandardError)}");
        }
    }

    private static string Clean(string text)
        => string.IsNullOrWhiteSpace(text) ? "未知错误" : text.Trim();
}