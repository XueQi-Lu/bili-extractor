namespace BiliExtractor.Core.Downloading;

public sealed class DownloadEngineOptions
{
    public int MaxConcurrency { get; init; } = 3;

    public int MaxRetries { get; init; } = 2;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    public string DownloadDirectory { get; init; } = DefaultDirectory();

    public IStreamDownloader? Downloader { get; init; }

    public IFfmpegMuxer? Muxer { get; init; }

    public static string DefaultDirectory()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrWhiteSpace(videos))
        {
            videos = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        return Path.Combine(videos, "BiliExtractor");
    }
}