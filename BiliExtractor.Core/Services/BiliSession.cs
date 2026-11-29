using BiliExtractor.Core.Models;
using BiliExtractor.Core.Security;

namespace BiliExtractor.Core.Services;

public sealed class BiliSession : IDisposable
{
    private readonly LinkParser _linkParser = new();
    private readonly IShortLinkResolver? _shortLinkResolver;
    private readonly bool _ownsResolver;

    public BiliSession(
        IBiliApiClient apiClient,
        ICredentialStore credentialStore,
        IShortLinkResolver? shortLinkResolver = null)
        : this(apiClient, credentialStore, shortLinkResolver, ownsResolver: false)
    {
    }

    private BiliSession(
        IBiliApiClient apiClient,
        ICredentialStore credentialStore,
        IShortLinkResolver? shortLinkResolver,
        bool ownsResolver)
    {
        Api = apiClient;
        CredentialStore = credentialStore;
        _shortLinkResolver = shortLinkResolver;
        _ownsResolver = ownsResolver;
    }

    public static BiliSession CreateDefault(string? appDataDirectory = null)
        => new(
            new BiliApiClient(),
            SecureCredentialStore.CreateDefault(appDataDirectory),
            new B23ShortLinkResolver(),
            ownsResolver: true);

    public IBiliApiClient Api { get; }

    public ICredentialStore CredentialStore { get; }

    public BiliCredential? Credential => Api.Credential;

    public bool IsLoggedIn => Api.IsLoggedIn;

    public async Task<bool> RestoreAsync(CancellationToken cancellationToken = default)
    {
        var credential = await CredentialStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (credential is null)
        {
            return false;
        }

        Api.SetCredential(credential);
        return true;
    }

    public Task<BiliLink> ParseLinkAsync(string? input, CancellationToken cancellationToken = default)
        => _linkParser.ParseAsync(input, _shortLinkResolver, cancellationToken);

    public async Task<VideoMetadata> ResolveAsync(string? input, CancellationToken cancellationToken = default)
    {
        var link = await ParseLinkAsync(input, cancellationToken).ConfigureAwait(false);
        return await Api.ResolveAsync(link, cancellationToken).ConfigureAwait(false);
    }

    public Task<PlaybackInfo> ProbeAsync(
        BiliLink link,
        EpisodeItem episode,
        CancellationToken cancellationToken = default)
        => Api.ProbePlaybackAsync(link, episode, cancellationToken);

    public Task<LoginQrSession> CreateLoginQrAsync(CancellationToken cancellationToken = default)
        => Api.CreateLoginQrAsync(cancellationToken);

    public async Task<LoginPollResult> PollLoginAsync(
        string qrCodeKey,
        CancellationToken cancellationToken = default)
    {
        var result = await Api.PollLoginAsync(qrCodeKey, cancellationToken).ConfigureAwait(false);

        if (result.Status == LoginPollStatus.Succeeded && result.Credential is not null)
        {
            await CredentialStore.SaveAsync(result.Credential, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async Task SetSessDataAsync(string sessData, CancellationToken cancellationToken = default)
    {
        var credential = BiliCredentialParser.Parse(sessData);
        Api.SetCredential(credential);
        await CredentialStore.SaveAsync(credential, cancellationToken).ConfigureAwait(false);
    }

    public Task<BiliUser?> GetCurrentUserAsync(CancellationToken cancellationToken = default)
        => Api.GetCurrentUserAsync(cancellationToken);

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        Api.SetCredential(null);
        await CredentialStore.DeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        (Api as IDisposable)?.Dispose();

        if (_ownsResolver)
        {
            (_shortLinkResolver as IDisposable)?.Dispose();
        }
    }
}