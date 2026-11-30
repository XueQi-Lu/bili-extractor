using System.Text;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Utilities;

public static class FileNameSanitizer
{
    public const int MaxBaseNameLength = 100;
    public const string FallbackBaseName = "untitled";
    public const string DefaultAudioLabel = "192K 高品质";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Sanitize(string? raw) => Clean(raw, FallbackBaseName);

    public static string BuildVideoFileName(string title, string? qualityLabel, EpisodeItem? episode = null)
        => AppendLabel(BuildBaseName(title, episode), qualityLabel) + ".mp4";

    public static string BuildAudioFileName(string title, string? audioLabel = null, EpisodeItem? episode = null)
        => AppendLabel(BuildBaseName(title, episode), string.IsNullOrWhiteSpace(audioLabel) ? DefaultAudioLabel : audioLabel) + ".m4a";

    public static string BuildCoverFileName(string title)
        => $"{Sanitize(title)} - 封面.jpg";

    public static string ResolveUniquePath(string directory, string fileName, Func<string, bool>? fileExists = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        fileExists ??= File.Exists;

        var candidate = Path.Combine(directory, fileName);
        if (!fileExists(candidate))
        {
            return candidate;
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var baseName = Path.GetFileNameWithoutExtension(fileName);

        for (var index = 1; index <= 999; index++)
        {
            candidate = Path.Combine(directory, $"{baseName} ({index}){extension}");
            if (!fileExists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException($"未能为“{fileName}”找到可用文件名。");
    }

    private static string BuildBaseName(string title, EpisodeItem? episode)
    {
        var name = Sanitize(title);
        if (episode is null)
        {
            return name;
        }

        var part = Clean(episode.Title, string.Empty);
        var index = Math.Max(1, episode.Index);
        return part.Length == 0 ? $"{name} - P{index}" : $"{name} - P{index} {part}";
    }

    private static string AppendLabel(string baseName, string? label)
    {
        var cleanLabel = Clean(label, string.Empty);
        return cleanLabel.Length == 0 ? baseName : $"{baseName} [{cleanLabel}]";
    }

    private static string Clean(string? raw, string fallback)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return fallback;
        }

        var builder = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            builder.Append(IsIllegal(c) ? '_' : c);
        }

        var name = CollapseWhitespace(builder.ToString())
            .Trim()
            .TrimStart('.')
            .TrimEnd('.', ' ')
            .Trim();

        name = Truncate(name, MaxBaseNameLength).TrimEnd('.', ' ');
        if (name.Length == 0)
        {
            return fallback;
        }

        var stem = name.Split('.')[0];
        return ReservedNames.Contains(stem) ? "_" + name : name;
    }

    private static bool IsIllegal(char c)
        => c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\r' or '\n' or '\t' || char.IsControl(c);

    private static string CollapseWhitespace(string value)
    {
        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;

        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..length];
    }
}