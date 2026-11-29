namespace BiliExtractor.Core.Services;

public interface IThumbnailService
{
    Task<string> GetThumbnailAsync(
        string url,
        int targetWidth,
        int targetHeight,
        CancellationToken cancellationToken = default);
}