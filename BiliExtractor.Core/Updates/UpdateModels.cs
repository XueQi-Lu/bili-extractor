using System.Text.RegularExpressions;

namespace BiliExtractor.Core.Updates;

public sealed record UpdateAsset(string Name, Uri DownloadUrl, long Size);

public sealed record UpdateRelease(
    Version Version,
    string TagName,
    string Title,
    string Notes,
    UpdateAsset Zip,
    UpdateAsset Sha256Sums);

public sealed record UpdateDownloadProgress(long ReceivedBytes, long? TotalBytes, double Percent);

public sealed record DownloadedUpdate(UpdateRelease Release, string ZipPath, string Sha256);

public class UpdateException : Exception
{
    public UpdateException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed class UpdateChecksumException : UpdateException
{
    public UpdateChecksumException(string message)
        : base(message)
    {
    }
}

public static partial class UpdateVersion
{
    public static Version Normalize(Version version)
        => new(
            version.Major,
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build));

    public static bool TryParseFormalTag(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        var match = FormalTagRegex().Match(tag);
        if (!match.Success
            || !int.TryParse(match.Groups["major"].Value, out var major)
            || !int.TryParse(match.Groups["minor"].Value, out var minor)
            || !int.TryParse(match.Groups["patch"].Value, out var patch))
        {
            return false;
        }

        version = new Version(major, minor, patch);
        return true;
    }

    [GeneratedRegex(@"^native-v(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FormalTagRegex();
}