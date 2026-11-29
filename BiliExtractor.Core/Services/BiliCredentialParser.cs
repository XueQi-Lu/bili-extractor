using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Services;

public static class BiliCredentialParser
{
    private static readonly string[] KnownKeys =
    {
        "SESSDATA", "bili_jct", "DedeUserID", "DedeUserID__ckMd5",
    };

    public static BiliCredential Parse(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            throw new BiliException(BiliErrorKind.Credential, "SESSDATA 不能为空。");
        }

        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            {
                throw new BiliException(BiliErrorKind.Credential, "登录跳转链接格式不正确。");
            }

            var fromQuery = FromRedirectUrl(uri);
            if (fromQuery is null)
            {
                throw new BiliException(BiliErrorKind.Credential, "登录跳转链接中没有找到 SESSDATA。");
            }

            return fromQuery;
        }

        if (text.Contains("SESSDATA=", StringComparison.OrdinalIgnoreCase))
        {
            var fromCookie = FromCookiePairs(text);
            if (fromCookie is null)
            {
                throw new BiliException(BiliErrorKind.Credential, "Cookie 文本中没有有效的 SESSDATA。");
            }

            return fromCookie;
        }

        ValidateSessData(text);
        return new BiliCredential
        {
            SessData = text,
            SavedAt = DateTimeOffset.Now,
        };
    }

    public static BiliCredential? FromLoginResponse(IEnumerable<string> setCookieHeaders, string? redirectUrl)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var header in setCookieHeaders ?? Array.Empty<string>())
        {
            var pair = header.Split(';', 2)[0];
            AddPair(values, pair);
        }

        if (!string.IsNullOrWhiteSpace(redirectUrl)
            && Uri.TryCreate(redirectUrl, UriKind.Absolute, out var uri))
        {
            foreach (var (key, value) in ParseQuery(uri.Query))
            {
                if (!values.ContainsKey(key))
                {
                    values[key] = value;
                }
            }
        }

        return Build(values);
    }

    private static BiliCredential? FromCookiePairs(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)
                ? part["Cookie:".Length..].Trim()
                : part;
            AddPair(values, pair);
        }

        return Build(values);
    }

    private static BiliCredential? FromRedirectUrl(Uri uri)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in ParseQuery(uri.Query))
        {
            values[key] = value;
        }

        return Build(values);
    }

    private static void AddPair(Dictionary<string, string> values, string pair)
    {
        var index = pair.IndexOf('=');
        if (index <= 0)
        {
            return;
        }

        var key = pair[..index].Trim();
        var value = pair[(index + 1)..].Trim();

        if (KnownKeys.Contains(key, StringComparer.OrdinalIgnoreCase) && value.Length > 0)
        {
            values[key] = value;
        }
    }

    private static BiliCredential? Build(IReadOnlyDictionary<string, string> values)
    {
        if (!values.TryGetValue("SESSDATA", out var sessData) || string.IsNullOrWhiteSpace(sessData))
        {
            return null;
        }

        ValidateSessData(sessData);

        long? mid = long.TryParse(Get(values, "DedeUserID"), out var id) && id > 0 ? id : null;

        return new BiliCredential
        {
            SessData = sessData.Trim(),
            BiliJct = Get(values, "bili_jct"),
            DedeUserId = Get(values, "DedeUserID"),
            DedeUserIdChecksum = Get(values, "DedeUserID__ckMd5"),
            Mid = mid,
            SavedAt = DateTimeOffset.Now,
        };
    }

    private static string? Get(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static void ValidateSessData(string sessData)
    {
        if (string.IsNullOrWhiteSpace(sessData))
        {
            throw new BiliException(BiliErrorKind.Credential, "SESSDATA 不能为空。");
        }

        if (sessData.Any(c => char.IsControl(c) || c == ';'))
        {
            throw new BiliException(BiliErrorKind.Credential, "SESSDATA 含有非法字符。");
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> ParseQuery(string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            yield break;
        }

        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }

            yield return new KeyValuePair<string, string>(
                part[..index],
                part[(index + 1)..]);
        }
    }
}