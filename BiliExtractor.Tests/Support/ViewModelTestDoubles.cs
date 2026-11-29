using BiliExtractor.Core.Models;
using BiliExtractor.Core.Security;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;

namespace BiliExtractor.Tests.Support;

internal sealed class StubBiliApiClient : IBiliApiClient
{
    public BiliCredential? Credential { get; private set; }

    public bool IsLoggedIn => Credential?.HasSession == true;

    public BiliUser? CurrentUser { get; set; }

    public Func<CancellationToken, Task<BiliUser?>>? CurrentUserHandler { get; set; }

    public Func<BiliLink, CancellationToken, Task<VideoMetadata>>? ResolveHandler { get; set; }

    public Func<CancellationToken, Task<LoginQrSession>>? CreateLoginQrHandler { get; set; }

    public Func<string, CancellationToken, Task<LoginPollResult>>? PollLoginHandler { get; set; }

    public Func<BiliLink, EpisodeItem, CancellationToken, Task<PlaybackInfo>>? ProbeHandler { get; set; }

    private int _probeCount;

    public int ProbeCount => Volatile.Read(ref _probeCount);

    public void SetCredential(BiliCredential? credential) => Credential = credential;

    public Task<VideoMetadata> ResolveAsync(BiliLink link, CancellationToken cancellationToken = default)
        => ResolveHandler?.Invoke(link, cancellationToken)
            ?? throw new InvalidOperationException("未配置 ResolveHandler。");

    public Task<BiliUser?> GetCurrentUserAsync(CancellationToken cancellationToken = default)
        => CurrentUserHandler?.Invoke(cancellationToken)
            ?? Task.FromResult(CurrentUser);

    public Task<PlaybackInfo> ProbePlaybackAsync(BiliLink link, EpisodeItem episode, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _probeCount);
        return ProbeHandler?.Invoke(link, episode, cancellationToken)
            ?? throw new InvalidOperationException("未配置 ProbeHandler。");
    }

    public Task<LoginQrSession> CreateLoginQrAsync(CancellationToken cancellationToken = default)
        => CreateLoginQrHandler?.Invoke(cancellationToken)
            ?? throw new InvalidOperationException("未配置 CreateLoginQrHandler。");

    public Task<LoginPollResult> PollLoginAsync(string qrCodeKey, CancellationToken cancellationToken = default)
        => PollLoginHandler?.Invoke(qrCodeKey, cancellationToken)
            ?? throw new InvalidOperationException("未配置 PollLoginHandler。");

    public Task<string> GetMergedVideoUrlAsync(BiliLink link, EpisodeItem episode, int qualityId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
}

internal sealed class InMemoryCredentialStore : ICredentialStore
{
    public BiliCredential? Credential { get; set; }

    public Exception? DeleteException { get; set; }

    public string? ActiveBackend => "test";

    public string? LastError => null;

    public Task<BiliCredential?> LoadAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Credential);

    public Task SaveAsync(BiliCredential credential, CancellationToken cancellationToken = default)
    {
        Credential = credential;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (DeleteException is not null)
        {
            return Task.FromException(DeleteException);
        }

        Credential = null;
        return Task.CompletedTask;
    }
}

internal sealed class StubThumbnailService : IThumbnailService
{
    public Task<string> GetThumbnailAsync(
        string url,
        int targetWidth,
        int targetHeight,
        CancellationToken cancellationToken = default)
        => Task.FromResult(string.Empty);
}

internal sealed class StubDesktopWindowService : IDesktopWindowService
{
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

    public Task<LoginResult?> ShowLoginAsync(BiliSession session) => Task.FromResult<LoginResult?>(null);

    public Task ShowSettingsAsync(MainWindowViewModel viewModel) => Task.CompletedTask;

    public void OpenFolder(string path)
    {
    }

    public void OpenFile(string path)
    {
    }

    public bool TryOpenFile(string path, out string? error)
    {
        error = null;
        return true;
    }

    public bool TryOpenDirectory(string path, out string? error)
    {
        error = null;
        return true;
    }

    public void OpenUrl(string url)
    {
    }

    public void ShutdownForUpdate()
    {
    }
}