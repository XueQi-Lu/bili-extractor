using System.Text.RegularExpressions;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Services;

public sealed class LinkParser
{
    private static readonly Regex BvRegex = new(@"BV[0-9A-Za-z]{10}", RegexOptions.Compiled);
    private static readonly Regex AvRegex = new(@"(?:^|[^0-9A-Za-z])av(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EpRegex = new(@"(?:^|[^0-9A-Za-z])ep(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SsRegex = new(@"(?:^|[^0-9A-Za-z])ss(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BareShortRegex = new(@"^(?:https?://)?b23\.tv/([A-Za-z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HttpUrlRegex = new(@"https?://[^\s]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SchemeLessUrlRegex = new(@"(?<![\w.-])(?:(?:www|m)\.)?(?:bilibili\.com|b23\.tv)/[^\s]*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ShortCodeRegex = new(@"^[A-Za-z0-9]+$", RegexOptions.Compiled);
    private static readonly char[] TrailingPunctuation = { ',', '，', '。', ';', '；', ')', '）', ']', '】', '}', '》', '"', '\'', '\u3002' };

    public BiliLink Parse(string? input)
    {
        var raw = (input ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            throw new BiliException(BiliErrorKind.InvalidLink, "请输入 B 站链接、BV 号或 av 号。");
        }

        var shortMatch = BareShortRegex.Match(raw);
        if (shortMatch.Success && !raw.Contains("://", StringComparison.Ordinal))
        {
            var code = shortMatch.Groups[1].Value;
            if (!ShortCodeRegex.IsMatch(code))
            {
                throw new BiliException(BiliErrorKind.ShortLinkFailed, "b23.tv 短链格式不正确。");
            }

            var pageFromRaw = ParsePageFromText(raw);
            if (TryParseDirectB23Code(code, pageFromRaw, raw) is { } directLink)
            {
                return directLink;
            }

            return new BiliLink
            {
                Kind = LinkKind.ShortLink,
                ShortCode = code,
                Page = pageFromRaw,
                Source = raw,
            };
        }

        var url = ExtractUrl(raw);
        if (url is not null)
        {
            if (!url.Contains("://", StringComparison.Ordinal))
            {
                url = "https://" + url;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                throw new BiliException(BiliErrorKind.InvalidLink, "链接格式不正确，请检查后重试。");
            }

            return ParseUri(uri, raw);
        }

        var page = ParsePageFromText(raw);
        var bv = BvRegex.Match(raw);
        if (bv.Success)
        {
            return Video(bv.Value, page, raw);
        }

        var av = AvRegex.Match(raw);
        if (av.Success)
        {
            return VideoByAid(av.Groups[1].Value, page, raw);
        }

        var ep = EpRegex.Match(raw);
        if (ep.Success)
        {
            return new BiliLink { Kind = LinkKind.BangumiEpisode, EpisodeId = ParseId(ep.Groups[1].Value), Source = raw };
        }

        var ss = SsRegex.Match(raw);
        if (ss.Success)
        {
            return new BiliLink { Kind = LinkKind.BangumiSeason, SeasonId = ParseId(ss.Groups[1].Value), Source = raw };
        }

        if (raw.All(char.IsDigit))
        {
            return VideoByAid(raw, page, raw);
        }

        throw new BiliException(
            BiliErrorKind.InvalidLink,
            "无法识别的链接。支持 BV 号、av 号、视频链接、b23.tv 短链、番剧 ep / ss 链接。");
    }

    public async Task<BiliLink> ParseAsync(
        string? input,
        IShortLinkResolver? shortLinkResolver,
        CancellationToken cancellationToken = default)
    {
        var link = Parse(input);
        if (link.Kind != LinkKind.ShortLink)
        {
            return link;
        }

        if (shortLinkResolver is null)
        {
            throw new BiliException(BiliErrorKind.ShortLinkFailed, "尚未配置短链解析器，请直接粘贴完整视频链接。");
        }

        var resolved = await shortLinkResolver.ResolveAsync(link.ShortCode!, cancellationToken).ConfigureAwait(false);
        var target = Parse(resolved.ToString());
        if (target.Kind == LinkKind.ShortLink)
        {
            throw new BiliException(BiliErrorKind.ShortLinkFailed, "短链跳转后仍是短链，无法解析。");
        }

        if (link.Page > 1 && target.Page <= 1)
        {
            target = target with { Page = link.Page };
        }

        return target with { Source = link.Source };
    }

    public static bool IsBilibiliHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        return host.Equals("bilibili.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsB23Host(string? host)
        => string.Equals(host, "b23.tv", StringComparison.OrdinalIgnoreCase);

    private static BiliLink ParseUri(Uri uri, string source)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new BiliException(BiliErrorKind.InvalidLink, "仅支持 http / https 链接。");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new BiliException(BiliErrorKind.InvalidLink, "链接包含可疑的用户信息，已拒绝解析。");
        }

        if (uri.Port is not (80 or 443))
        {
            throw new BiliException(BiliErrorKind.InvalidLink, "链接端口不受支持，仅接受 80 / 443。");
        }

        if (IsB23Host(uri.Host))
        {
            var code = uri.AbsolutePath.Trim('/');
            if (!ShortCodeRegex.IsMatch(code))
            {
                throw new BiliException(BiliErrorKind.ShortLinkFailed, "b23.tv 短链格式不正确。");
            }

            var pageFromUri = GetPage(uri);
            if (TryParseDirectB23Code(code, pageFromUri, source) is { } directLink)
            {
                return directLink;
            }

            return new BiliLink
            {
                Kind = LinkKind.ShortLink,
                ShortCode = code,
                Page = pageFromUri,
                Source = source,
            };
        }

        if (!IsBilibiliHost(uri.Host))
        {
            throw new BiliException(BiliErrorKind.InvalidLink, "仅支持 bilibili.com 与 b23.tv 的链接。");
        }

        var query = ParseQuery(uri.Query);
        var page = GetPage(uri);

        if (query.TryGetValue("ep_id", out var epQuery) && long.TryParse(epQuery, out var epId))
        {
            return new BiliLink { Kind = LinkKind.BangumiEpisode, EpisodeId = epId, Source = source };
        }

        if (query.TryGetValue("season_id", out var ssQuery) && long.TryParse(ssQuery, out var ssId))
        {
            return new BiliLink { Kind = LinkKind.BangumiSeason, SeasonId = ssId, Source = source };
        }

        if (query.TryGetValue("bvid", out var bvidQuery) && BvRegex.IsMatch(bvidQuery))
        {
            return Video(BvRegex.Match(bvidQuery).Value, page, source);
        }

        if (query.TryGetValue("aid", out var aidQuery) && long.TryParse(aidQuery, out _))
        {
            return VideoByAid(aidQuery, page, source);
        }

        var path = uri.AbsolutePath;

        var ep = Regex.Match(path, @"/bangumi/play/ep(\d+)", RegexOptions.IgnoreCase);
        if (ep.Success)
        {
            return new BiliLink
            {
                Kind = LinkKind.BangumiEpisode,
                EpisodeId = ParseId(ep.Groups[1].Value),
                Source = source,
            };
        }

        var ss = Regex.Match(path, @"/bangumi/play/ss(\d+)", RegexOptions.IgnoreCase);
        if (ss.Success)
        {
            return new BiliLink
            {
                Kind = LinkKind.BangumiSeason,
                SeasonId = ParseId(ss.Groups[1].Value),
                Source = source,
            };
        }

        var bv = BvRegex.Match(path);
        if (bv.Success)
        {
            return Video(bv.Value, page, source);
        }

        var av = Regex.Match(path, @"/av(\d+)", RegexOptions.IgnoreCase);
        if (av.Success)
        {
            return VideoByAid(av.Groups[1].Value, page, source);
        }

        throw new BiliException(
            BiliErrorKind.InvalidLink,
            "链接中没有找到 BV 号、av 号或番剧 ep / ss 标识。");
    }

    private static BiliLink Video(string bvid, int page, string source)
        => new()
        {
            Kind = LinkKind.Video,
            Bvid = bvid,
            Page = page,
            Source = source,
        };

    private static BiliLink VideoByAid(string aidText, int page, string source)
    {
        if (!long.TryParse(aidText, out var aid) || aid <= 0)
        {
            throw new BiliException(BiliErrorKind.InvalidLink, "av 号格式不正确。");
        }

        return new BiliLink
        {
            Kind = LinkKind.Video,
            Aid = aid,
            Page = page,
            Source = source,
        };
    }

    private static long ParseId(string text)
    {
        if (!long.TryParse(text, out var id) || id <= 0)
        {
            throw new BiliException(BiliErrorKind.InvalidLink, "番剧编号格式不正确。");
        }

        return id;
    }

    private static string? ExtractUrl(string raw)
    {
        var http = HttpUrlRegex.Match(raw);
        if (http.Success)
        {
            return TrimUrl(http.Value);
        }

        var schemeLess = SchemeLessUrlRegex.Match(raw);
        return schemeLess.Success ? TrimUrl(schemeLess.Value) : null;
    }

    private static BiliLink? TryParseDirectB23Code(string code, int page, string source)
    {
        if (code.Length == 12 && BvRegex.IsMatch(code) && code.StartsWith("BV", StringComparison.Ordinal))
        {
            return Video(code, page, source);
        }

        var av = Regex.Match(code, @"^av(\d+)$", RegexOptions.IgnoreCase);
        if (av.Success)
        {
            return VideoByAid(av.Groups[1].Value, page, source);
        }

        var ep = Regex.Match(code, @"^ep(\d+)$", RegexOptions.IgnoreCase);
        if (ep.Success && long.TryParse(ep.Groups[1].Value, out var episodeId))
        {
            return new BiliLink { Kind = LinkKind.BangumiEpisode, EpisodeId = episodeId, Source = source };
        }

        var ss = Regex.Match(code, @"^ss(\d+)$", RegexOptions.IgnoreCase);
        if (ss.Success && long.TryParse(ss.Groups[1].Value, out var seasonId))
        {
            return new BiliLink { Kind = LinkKind.BangumiSeason, SeasonId = seasonId, Source = source };
        }

        return null;
    }

    private static string TrimUrl(string url) => url.TrimEnd(TrailingPunctuation);

    private static int ParsePageFromText(string raw)
    {
        var match = Regex.Match(raw, @"[?&]p=(\d+)", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var page) && page > 0 ? page : 1;
    }

    private static int GetPage(Uri uri)
    {
        var query = ParseQuery(uri.Query);
        return query.TryGetValue("p", out var value) && int.TryParse(value, out var page) && page > 0 ? page : 1;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(part[..index]);
            var value = Uri.UnescapeDataString(part[(index + 1)..]);
            result[key] = value;
        }

        return result;
    }
}