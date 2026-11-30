using BiliExtractor.Core.Downloading;

namespace BiliExtractor.Tests;

public class DownloadTempCleanerTests
{
    [Fact]
    public void Cleanup_RemovesOnlyStaleTmpFiles()
    {
        var directory = NewTempDirectory();
        var now = DateTimeOffset.UtcNow;

        try
        {
            var staleTmp = Path.Combine(directory, "old.mp4.tmp");
            var recentTmp = Path.Combine(directory, "recent.mp4.tmp");
            var stalePart = Path.Combine(directory, "old.mp4.part");

            File.WriteAllText(staleTmp, "old");
            File.WriteAllText(recentTmp, "recent");
            File.WriteAllText(stalePart, "part");

            File.SetLastWriteTimeUtc(staleTmp, (now - TimeSpan.FromHours(25)).UtcDateTime);
            File.SetLastWriteTimeUtc(recentTmp, (now - TimeSpan.FromHours(1)).UtcDateTime);
            File.SetLastWriteTimeUtc(stalePart, (now - TimeSpan.FromHours(25)).UtcDateTime);

            var removed = DownloadTempCleaner.Cleanup(directory, TimeSpan.FromHours(24), now);

            Assert.Equal(1, removed);
            Assert.False(File.Exists(staleTmp));
            Assert.True(File.Exists(recentTmp));
            Assert.True(File.Exists(stalePart));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Cleanup_MissingDirectory_ReturnsZero()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        Assert.Equal(0, DownloadTempCleaner.Cleanup(missing, TimeSpan.FromHours(24)));
    }

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "bili-extractor-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}