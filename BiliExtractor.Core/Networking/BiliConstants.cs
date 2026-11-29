namespace BiliExtractor.Core.Networking;

public static class BiliConstants
{
    public const string ApiBase = "https://api.bilibili.com";
    public const string PassportBase = "https://passport.bilibili.com";
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public const string NoProxyEnvironmentVariable = "BILI_NO_PROXY";

    public static bool UseSystemProxy =>
        !string.Equals(
            Environment.GetEnvironmentVariable(NoProxyEnvironmentVariable),
            "1",
            StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, string> CreateHeaders() => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["User-Agent"] = UserAgent,
        ["Referer"] = "https://www.bilibili.com/",
        ["Origin"] = "https://www.bilibili.com",
        ["Accept"] = "application/json, text/plain, */*",
        ["Accept-Language"] = "zh-CN,zh;q=0.9,en;q=0.8",
    };
}