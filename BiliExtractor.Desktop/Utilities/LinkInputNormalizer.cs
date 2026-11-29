namespace BiliExtractor.Desktop.Utilities;

public static class LinkInputNormalizer
{
    public const int MaxItems = 30;

    public static IReadOnlyList<string> Normalize(string? input, out bool truncated)
    {
        truncated = false;
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var line in (input ?? string.Empty).Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || !seen.Add(trimmed))
            {
                continue;
            }

            if (result.Count >= MaxItems)
            {
                truncated = true;
                break;
            }

            result.Add(trimmed);
        }

        return result;
    }
}