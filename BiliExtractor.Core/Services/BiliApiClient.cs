using System.Globalization;
using System.Text.Json;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Networking;

namespace BiliExtractor.Core.Services;

public interface IBiliApiClient
{
    BiliCredential? Credential { get; }

    bool IsLoggedIn { get; }

    void SetCredential(BiliCredential? credential);

    Task<VideoMetadata> ResolveAsync(BiliLink link, CancellationToken cancellationToken = default);

    Task<PlaybackInfo> ProbePlaybackAsync(BiliLink link, EpisodeItem episode, CancellationToken cancellationToken = default);

    Task<string> GetMergedVideoUrlAsync(
        BiliLink link,
        EpisodeItem episode,
        int qualityId,
        CancellationToken cancellationToken = default);

    Task<LoginQrSession> CreateLoginQrAsync(CancellationToken cancellationToken = default);

    Task<LoginPollResult> PollLoginAsync(string qrCodeKey, CancellationToken cancellationToken = default);

    Task<BiliUser?> GetCurrentUserAsync(CancellationToken cancellationToken = default);
}

public sealed class BiliApiClient : IBiliApiClient, IDisposable
{
    private static readonly TimeSpan QrLifetime = TimeSpan.FromSeconds(180);

    private readonly IBiliHttpTransport _transport;
    private readonly IWbiKeyProvider _wbiKeyProvider;
    private readonly bool _ownsTransport;
    private readonly bool _ownsWbiKeyProvider;
    private readonly SemaphoreSlim _guestGate = new(1, 1);
    private volatile bool _guestCookiesReady;
    private volatile BiliCredential? _credential;

    public BiliApiClient(IBiliHttpTransport? transport = null, IWbiKeyProvider? wbiKeyProvider = null)
    {
        if (transport is null)
        {
            _transport = new BiliHttpTransport();
            _ownsTransport = true;
        }
        else
        {
            _transport = transport;
        }

        if (wbiKeyProvider is null)
        {
            _wbiKeyProvider = new WbiKeyProvider(_transport);
            _ownsWbiKeyProvider = true;
        }
        else
        {
            _wbiKeyProvider = wbiKeyProvider;
        }
    }

    public BiliCredential? Credential => _credential;

    public bool IsLoggedIn => _credential?.HasSession == true;

    public void SetCredential(BiliCredential? credential)
    {
        _credential = credential?.HasSession == true ? credential : null;
        _transport.ClearCookies();

        if (_credential is not null)
        {
            _transport.SetCookies(_credential.ToCookies());
        }

        _guestCookiesReady = false;
    }

    public async Task<VideoMetadata> ResolveAsync(BiliLink link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);

        switch (link.Kind)
        {
            case LinkKind.Video:
            {
                var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(link.Bvid))
                {
                    parameters["bvid"] = link.Bvid;
                }
                else if (link.Aid is > 0)
                {
                    parameters["aid"] = link.Aid.Value.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    throw new BiliException(BiliErrorKind.InvalidLink, "链接中缺少 BV 号或 av 号。");
                }

                var data = await GetApiAsync("/x/web-interface/wbi/view", parameters, signed: true, cancellationToken)
                    .ConfigureAwait(false);
                return ParseVideoMetadata(data);
            }

            case LinkKind.BangumiEpisode:
            case LinkKind.BangumiSeason:
            {
                var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
                if (link.Kind == LinkKind.BangumiEpisode)
                {
                    parameters["ep_id"] = link.EpisodeId!.Value.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    parameters["season_id"] = link.SeasonId!.Value.ToString(CultureInfo.InvariantCulture);
                }

                var data = await GetApiAsync("/pgc/view/web/season", parameters, signed: false, cancellationToken)
                    .ConfigureAwait(false);
                return ParseSeasonMetadata(data);
            }

            default:
                throw new BiliException(BiliErrorKind.InvalidLink, "短链尚未解析，请先通过 LinkParser 展开 b23.tv 短链。");
        }
    }

    public async Task<PlaybackInfo> ProbePlaybackAsync(
        BiliLink link,
        EpisodeItem episode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(episode);

        var isLoggedIn = IsLoggedIn;
        var snapshot = new PlayUrlSnapshot();

        // 并发请求 DURL 与 DASH 播放信息，将两次串行 RTT 缩短为单次 RTT。
        var durlTask = GetPlaybackDataAsync(link, episode, fnval: 1, cancellationToken);
        var dashTask = TryGetDashDataAsync(link, episode, cancellationToken);

        JsonElement durlData;
        try
        {
            durlData = await durlTask.ConfigureAwait(false);
        }
        catch
        {
            // 等待并吞掉并发 DASH 任务的非关键结果，避免产生未观察异常。
            _ = await dashTask.ConfigureAwait(false);
            throw;
        }

        ApplyDurl(snapshot, durlData);

        string? notice = null;
        var (dashData, dashError) = await dashTask.ConfigureAwait(false);

        if (HasDash(durlData))
        {
            ApplyDash(snapshot, durlData);
        }
        else if (dashData is { } validDash)
        {
            ApplyDash(snapshot, validDash);
        }
        else if (dashError is not null)
        {
            notice = $"音频或高清档位探测失败：{dashError.Message}";
        }

        if (snapshot.IsPreview)
        {
            var previewNotice = "该内容仅可试看片段，完整内容需要大会员或购买后观看。";
            notice = notice is null ? previewNotice : notice + "；" + previewNotice;
        }

        return QualitySelector.Build(snapshot, isLoggedIn, notice);
    }

    private async Task<(JsonElement? Data, BiliException? Error)> TryGetDashDataAsync(
        BiliLink link,
        EpisodeItem episode,
        CancellationToken cancellationToken)
    {
        try
        {
            var dashData = await GetPlaybackDataAsync(link, episode, fnval: 4048, cancellationToken)
                .ConfigureAwait(false);
            return (dashData, null);
        }
        catch (BiliException ex)
        {
            return (null, ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (null, null);
        }
    }

    public async Task<string> GetMergedVideoUrlAsync(
        BiliLink link,
        EpisodeItem episode,
        int qualityId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(episode);

        if (qualityId <= 0)
        {
            throw new BiliException(BiliErrorKind.Unsupported, "清晰度编号无效。");
        }

        var data = await GetPlaybackDataAsync(link, episode, fnval: 1, cancellationToken, qn: qualityId)
            .ConfigureAwait(false);

        var actualQuality = GetInt(data, "quality");
        if (actualQuality > 0 && actualQuality < qualityId)
        {
            throw new BiliException(
                BiliErrorKind.LoginRequired,
                $"服务器仅提供 {BiliQualityLabels.VideoLabel(actualQuality)}，"
                + $"无法下载所选 {BiliQualityLabels.VideoLabel(qualityId)}（可能需要登录或大会员）。");
        }

        var snapshot = new PlayUrlSnapshot();
        ApplyDurl(snapshot, data);

        if (snapshot.MergedUrls.Count == 0)
        {
            throw new BiliException(BiliErrorKind.Network, "未获取到可下载的合并流地址。");
        }

        return snapshot.MergedUrls[0];
    }

    public async Task<LoginQrSession> CreateLoginQrAsync(CancellationToken cancellationToken = default)
    {
        var uri = new Uri(BiliConstants.PassportBase + "/x/passport-login/web/qrcode/generate");
        var (root, _) = await SendJsonAsync(uri, cancellationToken).ConfigureAwait(false);

        var code = GetInt(root, "code");
        if (code != 0)
        {
            throw BiliErrorMapper.FromApi(code, GetString(root, "message"));
        }

        var data = GetPayload(root);
        var qrKey = GetString(data, "qrcode_key");
        var loginUrl = GetString(data, "url");
        if (string.IsNullOrWhiteSpace(qrKey) || string.IsNullOrWhiteSpace(loginUrl))
        {
            throw new BiliException(BiliErrorKind.Parse, "登录二维码返回数据不完整。");
        }

        return new LoginQrSession
        {
            QrCodeKey = qrKey,
            LoginUrl = loginUrl,
            ExpiresAt = DateTimeOffset.UtcNow.Add(QrLifetime),
        };
    }

    public async Task<LoginPollResult> PollLoginAsync(string qrCodeKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(qrCodeKey))
        {
            throw new BiliException(BiliErrorKind.Credential, "缺少二维码 key。");
        }

        var uri = new Uri(
            BiliConstants.PassportBase
            + "/x/passport-login/web/qrcode/poll?qrcode_key="
            + Uri.EscapeDataString(qrCodeKey)
            + "&source=main-fe-header");

        var (root, response) = await SendJsonAsync(uri, cancellationToken).ConfigureAwait(false);

        var code = GetInt(root, "code");
        if (code != 0)
        {
            throw BiliErrorMapper.FromApi(code, GetString(root, "message"));
        }

        var data = GetPayload(root);
        var state = GetInt(data, "code");

        switch (state)
        {
            case 86101:
                return new LoginPollResult { Status = LoginPollStatus.Waiting };
            case 86090:
                return new LoginPollResult { Status = LoginPollStatus.Scanned };
            case 86038:
                return new LoginPollResult { Status = LoginPollStatus.Expired };
            case 0:
                break;
            default:
                return new LoginPollResult
                {
                    Status = LoginPollStatus.Waiting,
                    Message = $"未知的扫码状态：{state}",
                };
        }

        var credential = BiliCredentialParser.FromLoginResponse(response.SetCookieHeaders, GetString(data, "url"));
        if (credential is null)
        {
            throw new BiliException(BiliErrorKind.Credential, "扫码已确认，但未能获取登录凭证（SESSDATA）。");
        }

        SetCredential(credential);

        BiliUser? user = null;
        try
        {
            user = await GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (BiliException)
        {
            // 凭证已到手，用户信息可以稍后再刷新
        }

        if (user is not null)
        {
            credential = credential with { Mid = user.Mid, UserName = user.Name };
            SetCredential(credential);
        }

        return new LoginPollResult
        {
            Status = LoginPollStatus.Succeeded,
            Credential = credential,
            User = user,
        };
    }

    public async Task<BiliUser?> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        var uri = new Uri(BiliConstants.ApiBase + "/x/web-interface/nav");
        var (root, _) = await SendJsonAsync(uri, cancellationToken).ConfigureAwait(false);

        if (_wbiKeyProvider is WbiKeyProvider wbiProvider)
        {
            wbiProvider.TrySeedFromNavPayload(root);
        }

        var code = GetInt(root, "code");
        if (code is -101 or -400)
        {
            return null;
        }

        if (code != 0)
        {
            throw BiliErrorMapper.FromApi(code, GetString(root, "message"));
        }

        var data = GetPayload(root);
        if (!GetBool(data, "isLogin"))
        {
            return null;
        }

        return new BiliUser
        {
            Mid = GetLong(data, "mid"),
            Name = GetString(data, "uname") ?? string.Empty,
            FaceUrl = NormalizeCover(GetString(data, "face")),
            Level = data.TryGetProperty("level_info", out var level) ? GetInt(level, "current_level") : 0,
            IsVip = GetBool(data, "vipStatus")
                || (data.TryGetProperty("vip", out var vip) && GetInt(vip, "status") > 0),
        };
    }

    private async Task<JsonElement> GetApiAsync(
        string path,
        IReadOnlyDictionary<string, string> parameters,
        bool signed,
        CancellationToken cancellationToken)
    {
        await EnsureGuestCookiesAsync(cancellationToken).ConfigureAwait(false);

        for (var attempt = 0; ; attempt++)
        {
            var url = signed
                ? BiliConstants.ApiBase + path + "?" + WbiSigner.Sign(
                    parameters,
                    await _wbiKeyProvider.GetMixinKeyAsync(attempt > 0, cancellationToken).ConfigureAwait(false))
                : BuildUrl(path, parameters);

            var response = await _transport
                .SendAsync(new Uri(url), HttpMethod.Get, BiliConstants.CreateHeaders(), cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == 412)
            {
                throw BiliErrorMapper.FromHttpStatus(412);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw BiliErrorMapper.FromHttpStatus(response.StatusCode);
            }

            JsonElement root;
            try
            {
                using var document = JsonDocument.Parse(response.Body);
                root = document.RootElement.Clone();
            }
            catch (JsonException ex)
            {
                throw new BiliException(BiliErrorKind.Parse, "B 站接口返回的不是有效 JSON。", null, ex);
            }

            var code = GetInt(root, "code");
            if (code == 0)
            {
                return GetPayload(root);
            }

            if (signed && attempt == 0 && code is -352 or -403)
            {
                continue;
            }

            throw BiliErrorMapper.FromApi(code, GetString(root, "message"));
        }
    }

    private async Task<JsonElement> GetPlaybackDataAsync(
        BiliLink link,
        EpisodeItem episode,
        int fnval,
        CancellationToken cancellationToken,
        int qn = 127)
    {
        if (episode.Cid <= 0)
        {
            throw new BiliException(BiliErrorKind.Parse, "缺少分 P 的 cid，无法获取播放流。");
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["cid"] = episode.Cid.ToString(CultureInfo.InvariantCulture),
            ["qn"] = qn.ToString(CultureInfo.InvariantCulture),
            ["fnval"] = fnval.ToString(CultureInfo.InvariantCulture),
            ["fourk"] = "1",
        };

        if (link.Kind == LinkKind.Video)
        {
            if (!string.IsNullOrWhiteSpace(link.Bvid))
            {
                parameters["bvid"] = link.Bvid;
            }
            else if (!string.IsNullOrWhiteSpace(episode.Bvid))
            {
                parameters["bvid"] = episode.Bvid;
            }
            else if (link.Aid is > 0)
            {
                parameters["aid"] = link.Aid.Value.ToString(CultureInfo.InvariantCulture);
            }
            else if (episode.Aid > 0)
            {
                parameters["aid"] = episode.Aid.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                throw new BiliException(BiliErrorKind.InvalidLink, "缺少视频编号，无法获取播放流。");
            }

            return await GetApiAsync("/x/player/wbi/playurl", parameters, signed: true, cancellationToken)
                .ConfigureAwait(false);
        }

        var episodeId = episode.EpisodeId ?? link.EpisodeId;
        if (episodeId is null or <= 0)
        {
            throw new BiliException(BiliErrorKind.Parse, "缺少剧集 ep_id，无法获取番剧播放流。");
        }

        parameters["ep_id"] = episodeId.Value.ToString(CultureInfo.InvariantCulture);
        return await GetApiAsync("/pgc/player/web/playurl", parameters, signed: false, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task EnsureGuestCookiesAsync(CancellationToken cancellationToken)
    {
        if (_guestCookiesReady)
        {
            return;
        }

        await _guestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_guestCookiesReady)
            {
                return;
            }

            try
            {
                var response = await _transport.SendAsync(
                    new Uri(BiliConstants.ApiBase + "/x/frontend/finger/spi"),
                    HttpMethod.Get,
                    BiliConstants.CreateHeaders(),
                    cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                using var document = JsonDocument.Parse(response.Body);
                if (!document.RootElement.TryGetProperty("data", out var data))
                {
                    return;
                }

                var cookies = new List<KeyValuePair<string, string>>();
                var b3 = GetString(data, "b_3");
                var b4 = GetString(data, "b_4");
                if (!string.IsNullOrWhiteSpace(b3))
                {
                    cookies.Add(new KeyValuePair<string, string>("buvid3", b3));
                }

                if (!string.IsNullOrWhiteSpace(b4))
                {
                    cookies.Add(new KeyValuePair<string, string>("buvid4", b4));
                }

                if (cookies.Count > 0)
                {
                    _transport.SetCookies(cookies);
                    _guestCookiesReady = true;
                }
            }
            catch (BiliException)
            {
                // 访客标识失败不阻断主流程
            }
            catch (JsonException)
            {
                // 同上
            }
        }
        finally
        {
            _guestGate.Release();
        }
    }

    private async Task<(JsonElement Root, BiliHttpResponse Response)> SendJsonAsync(
        Uri uri,
        CancellationToken cancellationToken)
    {
        await EnsureGuestCookiesAsync(cancellationToken).ConfigureAwait(false);

        var response = await _transport
            .SendAsync(uri, HttpMethod.Get, BiliConstants.CreateHeaders(), cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == 412)
        {
            throw BiliErrorMapper.FromHttpStatus(412);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw BiliErrorMapper.FromHttpStatus(response.StatusCode);
        }

        try
        {
            using var document = JsonDocument.Parse(response.Body);
            return (document.RootElement.Clone(), response);
        }
        catch (JsonException ex)
        {
            throw new BiliException(BiliErrorKind.Parse, "B 站接口返回的不是有效 JSON。", null, ex);
        }
    }

    private static string BuildUrl(string path, IReadOnlyDictionary<string, string> parameters)
    {
        var query = string.Join(
            "&",
            parameters.Select(pair =>
                $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

        return BiliConstants.ApiBase + path + (query.Length > 0 ? "?" + query : string.Empty);
    }

    private static void ApplyDurl(PlayUrlSnapshot snapshot, JsonElement data)
    {
        if (GetInt(data, "is_preview") == 1)
        {
            snapshot.IsPreview = true;
        }

        var defaultQuality = GetInt(data, "quality");
        if (defaultQuality > 0)
        {
            snapshot.DefaultQualityId = defaultQuality;
        }

        var ids = ReadIntArray(data, "accept_quality");
        var descriptions = ReadStringArray(data, "accept_description");

        for (var i = 0; i < ids.Count; i++)
        {
            if (snapshot.AcceptedQualities.Any(q => q.Id == ids[i]))
            {
                continue;
            }

            var label = i < descriptions.Count && !string.IsNullOrWhiteSpace(descriptions[i])
                ? descriptions[i]
                : BiliQualityLabels.VideoLabel(ids[i]);

            snapshot.AcceptedQualities.Add(new QualityLabel { Id = ids[i], Label = label });
        }

        if (snapshot.AcceptedQualities.Count == 0
            && data.TryGetProperty("support_formats", out var formats)
            && formats.ValueKind == JsonValueKind.Array)
        {
            foreach (var format in formats.EnumerateArray())
            {
                var id = GetInt(format, "quality");
                if (id <= 0)
                {
                    continue;
                }

                var label = GetString(format, "new_description")
                    ?? GetString(format, "display_desc")
                    ?? BiliQualityLabels.VideoLabel(id);

                snapshot.AcceptedQualities.Add(new QualityLabel { Id = id, Label = label });
            }
        }

        if (data.TryGetProperty("durl", out var durl) && durl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in durl.EnumerateArray())
            {
                var url = GetString(item, "url") ?? GetString(item, "base_url");
                if (!string.IsNullOrWhiteSpace(url) && !snapshot.MergedUrls.Contains(url))
                {
                    snapshot.MergedUrls.Add(url);
                }

                foreach (var backup in ReadBackupUrls(item))
                {
                    if (backup != url && !snapshot.MergedBackupUrls.Contains(backup))
                    {
                        snapshot.MergedBackupUrls.Add(backup);
                    }
                }
            }
        }
    }

    private static void ApplyDash(PlayUrlSnapshot snapshot, JsonElement data)
    {
        if (!data.TryGetProperty("dash", out var dash) || dash.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (dash.TryGetProperty("video", out var videos) && videos.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in videos.EnumerateArray())
            {
                var stream = ParseVideoStream(item);
                if (stream is not null
                    && !snapshot.DashVideos.Any(v => v.QualityId == stream.QualityId && v.Url == stream.Url))
                {
                    snapshot.DashVideos.Add(stream);
                }
            }
        }

        if (dash.TryGetProperty("audio", out var audios) && audios.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in audios.EnumerateArray())
            {
                var stream = ParseAudioStream(item, 0);
                if (stream is not null
                    && !snapshot.DashAudios.Any(a => a.Id == stream.Id && a.Url == stream.Url))
                {
                    snapshot.DashAudios.Add(stream);
                }
            }
        }

        AddExtraAudio(snapshot, dash, "dolby", 30250);
        AddExtraAudio(snapshot, dash, "flac", 30251);
    }

    private static void AddExtraAudio(PlayUrlSnapshot snapshot, JsonElement dash, string property, int fallbackId)
    {
        if (!dash.TryGetProperty(property, out var container)
            || container.ValueKind != JsonValueKind.Object
            || !container.TryGetProperty("audio", out var audio))
        {
            return;
        }

        if (audio.ValueKind == JsonValueKind.Object)
        {
            TryAddAudioStream(snapshot, audio, fallbackId);
            return;
        }

        if (audio.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in audio.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    TryAddAudioStream(snapshot, item, fallbackId);
                }
            }
        }
    }

    private static void TryAddAudioStream(PlayUrlSnapshot snapshot, JsonElement audio, int fallbackId)
    {
        var stream = ParseAudioStream(audio, fallbackId);
        if (stream is not null && !snapshot.DashAudios.Any(a => a.Id == stream.Id && a.Url == stream.Url))
        {
            snapshot.DashAudios.Add(stream);
        }
    }

    private static VideoStreamInfo? ParseVideoStream(JsonElement item)
    {
        var id = GetInt(item, "id");
        var url = GetString(item, "baseUrl") ?? GetString(item, "base_url") ?? GetString(item, "url");
        if (id <= 0 || string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        return new VideoStreamInfo
        {
            QualityId = id,
            Label = BiliQualityLabels.VideoLabel(id),
            Url = url,
            BackupUrl = GetFirstString(item, "backupUrl", "backup_url"),
            BackupUrls = ReadBackupUrls(item),
            Codecs = GetString(item, "codecs") ?? string.Empty,
            CodecId = GetInt(item, "codecid"),
            FrameRate = GetString(item, "frameRate") ?? GetString(item, "frame_rate") ?? string.Empty,
            Bandwidth = GetInt(item, "bandwidth"),
            Width = GetInt(item, "width"),
            Height = GetInt(item, "height"),
        };
    }

    private static AudioStreamInfo? ParseAudioStream(JsonElement item, int fallbackId)
    {
        var id = GetInt(item, "id");
        if (id <= 0)
        {
            id = fallbackId;
        }

        var url = GetString(item, "baseUrl") ?? GetString(item, "base_url") ?? GetString(item, "url");
        if (id <= 0 || string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var bandwidth = GetInt(item, "bandwidth");
        return new AudioStreamInfo
        {
            Id = id,
            Label = BiliQualityLabels.AudioLabel(id, bandwidth),
            Url = url,
            BackupUrls = ReadBackupUrls(item),
            Bandwidth = bandwidth,
            Codecs = GetString(item, "codecs") ?? string.Empty,
        };
    }

    private static bool HasDash(JsonElement data)
        => data.TryGetProperty("dash", out var dash)
            && dash.ValueKind == JsonValueKind.Object
            && dash.TryGetProperty("video", out var videos)
            && videos.ValueKind == JsonValueKind.Array
            && videos.GetArrayLength() > 0;

    private static VideoMetadata ParseVideoMetadata(JsonElement data)
    {
        var bvid = GetString(data, "bvid") ?? string.Empty;
        var aid = GetLong(data, "aid");
        var index = 1;
        var episodes = new List<EpisodeItem>();

        if (data.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array)
        {
            foreach (var page in pages.EnumerateArray())
            {
                var cid = GetLong(page, "cid");
                if (cid > 0)
                {
                    var pageIndex = GetInt(page, "page");
                    if (pageIndex <= 0)
                    {
                        pageIndex = index;
                    }

                    episodes.Add(new EpisodeItem
                    {
                        Index = pageIndex,
                        Cid = cid,
                        Aid = aid,
                        Bvid = bvid,
                        Title = GetString(page, "part") ?? $"P{pageIndex}",
                        Duration = TimeSpan.FromSeconds(GetLong(page, "duration")),
                    });
                }

                index++;
            }
        }

        if (episodes.Count <= 1)
        {
            var seasonEpisodes = ParseUgcSeasonEpisodes(data);
            if (seasonEpisodes.Count > 1)
            {
                episodes = seasonEpisodes;
            }
        }

        if (episodes.Count == 0)
        {
            var cid = GetLong(data, "cid");
            if (cid > 0)
            {
                episodes.Add(new EpisodeItem
                {
                    Index = 1,
                    Cid = cid,
                    Aid = aid,
                    Bvid = bvid,
                    Title = GetString(data, "title") ?? "P1",
                    Duration = TimeSpan.FromSeconds(GetLong(data, "duration")),
                });
            }
        }

        return new VideoMetadata
        {
            Aid = aid,
            Bvid = bvid,
            Title = GetString(data, "title") ?? "未命名视频",
            CoverUrl = NormalizeCover(GetString(data, "pic")),
            Duration = TimeSpan.FromSeconds(GetLong(data, "duration")),
            OwnerName = data.TryGetProperty("owner", out var owner)
                ? GetString(owner, "name") ?? "未知 UP"
                : "未知 UP",
            IsBangumi = false,
            Episodes = episodes,
        };
    }

    private static List<EpisodeItem> ParseUgcSeasonEpisodes(JsonElement data)
    {
        var result = new List<EpisodeItem>();
        if (!data.TryGetProperty("ugc_season", out var ugcSeason)
            || ugcSeason.ValueKind != JsonValueKind.Object
            || !ugcSeason.TryGetProperty("sections", out var sections)
            || sections.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var seenCids = new HashSet<long>();
        var index = 1;

        foreach (var section in sections.EnumerateArray())
        {
            if (section.ValueKind != JsonValueKind.Object
                || !section.TryGetProperty("episodes", out var sectionEpisodes)
                || sectionEpisodes.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in sectionEpisodes.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var cid = GetLong(item, "cid");
                if (cid <= 0 || !seenCids.Add(cid))
                {
                    continue;
                }

                var epAid = GetLong(item, "aid");
                var epBvid = GetString(item, "bvid") ?? string.Empty;
                var epTitle = GetString(item, "title");
                var epDuration = 0L;

                if (item.TryGetProperty("arc", out var arc) && arc.ValueKind == JsonValueKind.Object)
                {
                    epDuration = GetLong(arc, "duration");
                    if (string.IsNullOrWhiteSpace(epTitle))
                    {
                        epTitle = GetString(arc, "title");
                    }
                }

                if (epDuration <= 0 && item.TryGetProperty("page", out var page) && page.ValueKind == JsonValueKind.Object)
                {
                    epDuration = GetLong(page, "duration");
                }

                result.Add(new EpisodeItem
                {
                    Index = index++,
                    Cid = cid,
                    Aid = epAid,
                    Bvid = epBvid,
                    Title = string.IsNullOrWhiteSpace(epTitle) ? $"P{index - 1}" : epTitle,
                    Duration = epDuration > 0 ? TimeSpan.FromSeconds(epDuration) : TimeSpan.Zero,
                });
            }
        }

        return result;
    }

    private static VideoMetadata ParseSeasonMetadata(JsonElement data)
    {
        var title = GetString(data, "season_title") ?? GetString(data, "title") ?? "未命名番剧";
        var episodes = new List<EpisodeItem>();
        var seenEpisodeIds = new HashSet<long>();
        var seenCids = new HashSet<long>();
        var index = 1;

        void AppendBangumiEpisodes(JsonElement list, string? sectionTitle)
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var cid = GetLong(item, "cid");
                if (cid <= 0)
                {
                    continue;
                }

                var episodeId = GetLong(item, "id");
                if (episodeId <= 0)
                {
                    episodeId = GetLong(item, "ep_id");
                }

                if (episodeId > 0)
                {
                    if (!seenEpisodeIds.Add(episodeId))
                    {
                        continue;
                    }
                }
                else if (!seenCids.Add(cid))
                {
                    continue;
                }

                var longTitle = GetString(item, "long_title");
                var shortTitle = GetString(item, "title");
                var part = !string.IsNullOrWhiteSpace(longTitle)
                    ? longTitle
                    : !string.IsNullOrWhiteSpace(shortTitle) ? shortTitle : $"第 {index} 话";

                if (!string.IsNullOrWhiteSpace(sectionTitle))
                {
                    part = $"[{sectionTitle}] {part}";
                }

                var durationMs = GetLong(item, "duration");
                episodes.Add(new EpisodeItem
                {
                    Index = index,
                    Cid = cid,
                    Aid = GetLong(item, "aid"),
                    Bvid = GetString(item, "bvid") ?? string.Empty,
                    EpisodeId = episodeId > 0 ? episodeId : null,
                    Title = part,
                    Duration = durationMs > 0 ? TimeSpan.FromMilliseconds(durationMs) : TimeSpan.Zero,
                });

                index++;
            }
        }

        if (data.TryGetProperty("episodes", out var items))
        {
            AppendBangumiEpisodes(items, sectionTitle: null);
        }

        if (data.TryGetProperty("section", out var sections) && sections.ValueKind == JsonValueKind.Array)
        {
            foreach (var section in sections.EnumerateArray())
            {
                if (section.ValueKind != JsonValueKind.Object
                    || !section.TryGetProperty("episodes", out var extraEpisodes))
                {
                    continue;
                }

                var sectionTitle = GetString(section, "title");
                AppendBangumiEpisodes(extraEpisodes, sectionTitle);
            }
        }

        if (episodes.Count == 0)
        {
            throw new BiliException(BiliErrorKind.NotFound, "该番剧没有可解析的剧集。");
        }

        var seasonId = GetLong(data, "season_id");

        return new VideoMetadata
        {
            Bvid = episodes[0].Bvid,
            Aid = episodes[0].Aid,
            Title = title,
            CoverUrl = NormalizeCover(GetString(data, "cover")),
            OwnerName = "番剧",
            IsBangumi = true,
            SeasonId = seasonId > 0 ? seasonId : null,
            SeasonTitle = title,
            Episodes = episodes,
        };
    }

    private static JsonElement GetPayload(JsonElement root)
    {
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            return data;
        }

        if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object)
        {
            return result;
        }

        return root;
    }

    private static string NormalizeCover(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        return url.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase).Split('@')[0];
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.String => property.GetString(),
            JsonValueKind.Number => property.ToString(),
            _ => null,
        };
    }

    private static int GetInt(JsonElement element, string name)
    {
        var value = GetLong(element, name);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : 0;
    }

    private static long GetLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            return 0;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number))
        {
            return number;
        }

        if (property.ValueKind == JsonValueKind.String
            && long.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return 0;
    }

    private static bool GetBool(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            return false;
        }

        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => GetLong(element, name) > 0,
            JsonValueKind.String => bool.TryParse(property.GetString(), out var value) && value,
            _ => false,
        };
    }

    private static List<int> ReadIntArray(JsonElement element, string name)
    {
        var result = new List<int>();
        if (!element.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var value))
            {
                result.Add(value);
            }
            else if (item.ValueKind == JsonValueKind.String
                && int.TryParse(item.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    private static List<string> ReadStringArray(JsonElement element, string name)
    {
        var result = new List<string>();
        if (!element.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                result.Add(item.GetString() ?? string.Empty);
            }
        }

        return result;
    }

    private static IReadOnlyList<string> ReadBackupUrls(JsonElement element)
    {
        var result = new List<string>();

        foreach (var name in new[] { "backup_url", "backupUrl" })
        {
            foreach (var value in ReadStringArray(element, name))
            {
                if (!string.IsNullOrWhiteSpace(value) && !result.Contains(value))
                {
                    result.Add(value);
                }
            }
        }

        return result;
    }

    private static string? GetFirstString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
            {
                continue;
            }

            if (property.ValueKind == JsonValueKind.String)
            {
                var value = property.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
            else if (property.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in property.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        return item.GetString();
                    }
                }
            }
        }

        return null;
    }

    public void Dispose()
    {
        _guestGate.Dispose();

        if (_ownsWbiKeyProvider)
        {
            (_wbiKeyProvider as IDisposable)?.Dispose();
        }

        if (_ownsTransport)
        {
            (_transport as IDisposable)?.Dispose();
        }
    }
}