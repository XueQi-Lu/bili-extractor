using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;

namespace BiliExtractor.Tests;

public class SettingsServiceTests
{
    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var directory = NewTempDirectory();
        try
        {
            var service = new SettingsService(Path.Combine(directory, "settings.json"));

            var settings = service.Load();

            Assert.Equal(DownloadEngineOptions.DefaultDirectory(), settings.DownloadDirectory);
            Assert.Equal(ExtractMode.Video, settings.Mode);
            Assert.Equal(AppTheme.Light, settings.Theme);
            Assert.True(settings.WindowWidth > 0);
            Assert.True(settings.WindowHeight > 0);
            Assert.False(settings.IsMaximized);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Load_BlankDownloadDirectory_RestoresDefaultAndPreservesOtherSettings(string directoryValue)
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var json = $$"""
                         {
                           "DownloadDirectory": "{{directoryValue}}",
                           "Mode": "Audio",
                           "Theme": "Dark",
                           "WindowWidth": 1000,
                           "WindowHeight": 700,
                           "WindowX": 12,
                           "WindowY": 34,
                           "IsMaximized": true
                         }
                         """;
            File.WriteAllText(path, json);

            var settings = new SettingsService(path).Load();

            Assert.Equal(DownloadEngineOptions.DefaultDirectory(), settings.DownloadDirectory);
            Assert.Equal(ExtractMode.Audio, settings.Mode);
            Assert.Equal(AppTheme.Dark, settings.Theme);
            Assert.Equal(1000, settings.WindowWidth);
            Assert.Equal(700, settings.WindowHeight);
            Assert.Equal(12, settings.WindowX);
            Assert.Equal(34, settings.WindowY);
            Assert.True(settings.IsMaximized);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Load_InvalidJson_ReturnsDefaults()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            File.WriteAllText(path, "{ not-valid-json");

            var settings = new SettingsService(path).Load();

            Assert.Equal(DownloadEngineOptions.DefaultDirectory(), settings.DownloadDirectory);
            Assert.Equal(ExtractMode.Video, settings.Mode);
            Assert.Equal(AppTheme.Light, settings.Theme);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Load_UnreadableFile_FallsBackToDefaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            File.WriteAllText(path, """{"Mode":"Audio","Theme":"Dark"}""");

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var settings = new SettingsService(path).Load();

                Assert.Equal(DownloadEngineOptions.DefaultDirectory(), settings.DownloadDirectory);
                Assert.Equal(ExtractMode.Video, settings.Mode);
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllSettings()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var service = new SettingsService(path);
            var expected = new AppSettings
            {
                DownloadDirectory = Path.Combine(directory, "downloads"),
                Mode = ExtractMode.Cover,
                Theme = AppTheme.Dark,
                WindowWidth = 1200,
                WindowHeight = 800,
                WindowX = -10,
                WindowY = 40,
                IsMaximized = false,
            };

            service.Save(expected);
            var actual = new SettingsService(path).Load();

            Assert.Equal(expected.DownloadDirectory, actual.DownloadDirectory);
            Assert.Equal(expected.Mode, actual.Mode);
            Assert.Equal(expected.Theme, actual.Theme);
            Assert.Equal(expected.WindowWidth, actual.WindowWidth);
            Assert.Equal(expected.WindowHeight, actual.WindowHeight);
            Assert.Equal(expected.WindowX, actual.WindowX);
            Assert.Equal(expected.WindowY, actual.WindowY);
            Assert.Equal(expected.IsMaximized, actual.IsMaximized);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Save_DoesNotLeaveTemporaryFile()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var service = new SettingsService(path);

            service.Save(new AppSettings { DownloadDirectory = Path.Combine(directory, "downloads") });

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SaveAndLoad_PersistsUpdateCheckSettings()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var service = new SettingsService(path);
            var lastCheck = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

            service.Save(new AppSettings
            {
                UpdateCheckFrequency = UpdateCheckFrequency.Weekly,
                LastUpdateCheckUtc = lastCheck,
            });

            var loaded = service.Load();

            Assert.Equal(UpdateCheckFrequency.Weekly, loaded.UpdateCheckFrequency);
            Assert.Equal(lastCheck, loaded.LastUpdateCheckUtc);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSystemTheme()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var service = new SettingsService(path);

            service.Save(new AppSettings { Theme = AppTheme.System });
            var loaded = service.Load();

            Assert.Equal(AppTheme.System, loaded.Theme);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsPreferredVideoCodec()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var service = new SettingsService(path);

            service.Save(new AppSettings { PreferredVideoCodec = VideoCodecPreference.Hevc });
            var loaded = service.Load();

            Assert.Equal(VideoCodecPreference.Hevc, loaded.PreferredVideoCodec);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void AppLogger_WritesAndPrunesExpiredLogs()
    {
        var directory = NewTempDirectory();
        try
        {
            var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
            AppLogger.WriteToDirectory(directory, "INFO", "Test", "hello log", timestamp: now);
            var activeLog = Path.Combine(directory, "app-20261208.log");
            Assert.True(File.Exists(activeLog));
            Assert.Contains("hello log", File.ReadAllText(activeLog));

            var oldLog = Path.Combine(directory, "app-20261101.log");
            File.WriteAllText(oldLog, "stale");
            File.SetLastWriteTimeUtc(oldLog, (now - TimeSpan.FromDays(10)).UtcDateTime);

            var removed = AppLogger.PruneOldLogs(directory, TimeSpan.FromDays(7), now);

            Assert.Equal(1, removed);
            Assert.False(File.Exists(oldLog));
            Assert.True(File.Exists(activeLog));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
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