using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BiliExtractor.Core.Networking;

public static class WbiSigner
{
    private static readonly int[] MixinKeyEncTab =
    {
        46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49,
        33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40,
        61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11,
        36, 20, 34, 44, 52,
    };

    private const string FilteredChars = "!'()*";

    public static string ComputeMixinKey(string imgKey, string subKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imgKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(subKey);

        var original = imgKey + subKey;
        var builder = new StringBuilder(32);
        foreach (var index in MixinKeyEncTab)
        {
            if (index < original.Length)
            {
                builder.Append(original[index]);
            }

            if (builder.Length == 32)
            {
                break;
            }
        }

        return builder.ToString();
    }

    public static string Sign(
        IReadOnlyDictionary<string, string> parameters,
        string mixinKey,
        DateTimeOffset timestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mixinKey);

        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
        {
            sorted[key] = FilterValue(value);
        }

        sorted["wts"] = timestamp.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        var query = string.Join(
            "&",
            sorted.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

        var signature = Md5Hex(query + mixinKey);
        return $"{query}&w_rid={signature}";
    }

    public static string Sign(IReadOnlyDictionary<string, string> parameters, string mixinKey)
        => Sign(parameters, mixinKey, DateTimeOffset.UtcNow);

    private static string FilterValue(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (FilteredChars.IndexOf(c) < 0)
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static string Md5Hex(string text)
        => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}