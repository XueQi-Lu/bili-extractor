using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Desktop.Models;

public sealed class AppSettings
{
    public string DownloadDirectory { get; set; } = DownloadEngineOptions.DefaultDirectory();

    public ExtractMode Mode { get; set; } = ExtractMode.Video;

    public AppTheme Theme { get; set; } = AppTheme.Light;

    public VideoCodecPreference PreferredVideoCodec { get; set; } = VideoCodecPreference.Auto;

    public double WindowWidth { get; set; } = 1280;

    public double WindowHeight { get; set; } = 860;

    public double? WindowX { get; set; }

    public double? WindowY { get; set; }

    public bool IsMaximized { get; set; }

    public UpdateCheckFrequency UpdateCheckFrequency { get; set; } = UpdateCheckFrequency.Daily;

    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
}