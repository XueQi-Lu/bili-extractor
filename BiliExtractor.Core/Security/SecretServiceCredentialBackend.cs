using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Security;

public sealed class SecretServiceCredentialBackend : ICredentialBackend
{
    private readonly IProcessRunner _runner;
    private readonly string? _executable;

    public SecretServiceCredentialBackend(IProcessRunner runner, string? executablePath = null)
    {
        _runner = runner;
        _executable = executablePath ?? FindExecutable("secret-tool");
    }

    public string Name => "Linux Secret Service";

    public bool IsAvailable
        => OperatingSystem.IsLinux()
            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS"))
            && _executable is not null;

    public async Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            _executable!,
            new[] { "lookup", "application", "bili-extractor", "type", "credential" },
            null,
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            return null;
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
            throw new BiliException(BiliErrorKind.Credential, "Secret Service 中的凭证数据已损坏。", null, ex);
        }
    }

    public async Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            _executable!,
            new[]
            {
                "store", "--label", "哔哩提取器",
                "application", "bili-extractor",
                "type", "credential",
            },
            Convert.ToBase64String(payload),
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new BiliException(
                BiliErrorKind.Storage,
                $"写入 Secret Service 失败：{Clean(result.StandardError)}");
        }
    }

    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            _executable!,
            new[] { "clear", "application", "bili-extractor", "type", "credential" },
            null,
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new BiliException(
                BiliErrorKind.Storage,
                $"删除 Secret Service 凭证失败：{Clean(result.StandardError)}");
        }
    }

    private static string Clean(string text)
        => string.IsNullOrWhiteSpace(text) ? "未知错误" : text.Trim();

    private static string? FindExecutable(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return File.Exists("/usr/bin/secret-tool") ? "/usr/bin/secret-tool" : null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return File.Exists("/usr/bin/secret-tool") ? "/usr/bin/secret-tool" : null;
    }
}