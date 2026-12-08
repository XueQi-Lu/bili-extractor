using System.Text.RegularExpressions;

namespace BiliExtractor.Desktop.Utilities;

public static class LinkInputNormalizer
{
    public const int MaxItems = 30;

    private static readonly Regex StandaloneLinkTokenRegex = new(
        @"^(?:https?://\S+|(?:www\.|m\.)?(?:bilibili\.com|b23\.tv)/\S+|BV[0-9A-Za-z]{10}(?:\?p=\d+)?|av\d+|ep\d+|ss\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<string> Normalize(string? input, out bool truncated)
    {
        truncated = false;
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var line in (input ?? string.Empty).Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            foreach (var item in ExpandLine(trimmed))
            {
                if (!seen.Add(item))
                {
                    continue;
                }

                if (result.Count >= MaxItems)
                {
                    truncated = true;
                    return result;
                }

                result.Add(item);
            }
        }

        return result;
    }

    private static IEnumerable<string> ExpandLine(string trimmedLine)
    {
        // 仅当整行由多个空格分隔的独立 B 站链接/编号组成时拆分；
        // 若包含分享标题（如 "【标题】 https://b23.tv/xxx"），则保留整行交给 LinkParser 提取。
        var parts = trimmedLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && parts.All(part => StandaloneLinkTokenRegex.IsMatch(part)))
        {
            return parts;
        }

        return new[] { trimmedLine };
    }
}