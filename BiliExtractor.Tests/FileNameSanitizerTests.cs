using BiliExtractor.Core.Models;
using BiliExtractor.Core.Utilities;

namespace BiliExtractor.Tests;

public class FileNameSanitizerTests
{
    [Fact]
    public void Sanitize_ReplacesIllegalCharacters()
    {
        Assert.Equal("a_b_c_d_e_f_g_h_i_j", FileNameSanitizer.Sanitize("a<b>c:d\"e/f\\g|h?i*j"));
    }

    [Fact]
    public void Sanitize_ReplacesControlCharacters()
    {
        Assert.Equal("a_b_c_d", FileNameSanitizer.Sanitize("a\rb\nc\td"));
    }

    [Fact]
    public void Sanitize_CollapsesWhitespaceAndTrims()
    {
        Assert.Equal("视频 标题", FileNameSanitizer.Sanitize("  视频   标题  "));
        Assert.Equal("a b", FileNameSanitizer.Sanitize("a\u00A0\u00A0b"));
    }

    [Fact]
    public void Sanitize_StripsLeadingDotsAndTrailingDotsOrSpaces()
    {
        Assert.Equal("标题", FileNameSanitizer.Sanitize(".标题"));
        Assert.Equal("标题", FileNameSanitizer.Sanitize("标题..."));
        Assert.Equal("标题", FileNameSanitizer.Sanitize("标题 . "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    public void Sanitize_ReturnsFallbackForBlankInput(string? raw)
    {
        Assert.Equal(FileNameSanitizer.FallbackBaseName, FileNameSanitizer.Sanitize(raw));
    }

    [Fact]
    public void Sanitize_TruncatesToMaxLength()
    {
        var result = FileNameSanitizer.Sanitize(new string('a', 150));

        Assert.Equal(FileNameSanitizer.MaxBaseNameLength, result.Length);
    }

    [Fact]
    public void Sanitize_DoesNotSplitSurrogatePairWhenTruncating()
    {
        var result = FileNameSanitizer.Sanitize(new string('a', 99) + "😀😀");

        Assert.Equal(99, result.Length);
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("nul", "_nul")]
    [InlineData("COM1", "_COM1")]
    [InlineData("LPT9.txt", "_LPT9.txt")]
    [InlineData("console", "console")]
    public void Sanitize_PrefixesWindowsReservedDeviceNames(string raw, string expected)
    {
        Assert.Equal(expected, FileNameSanitizer.Sanitize(raw));
    }

    [Fact]
    public void BuildVideoFileName_UsesTitleAndQuality()
    {
        var name = FileNameSanitizer.BuildVideoFileName("【测试】视频标题", "1080P");

        Assert.Equal("【测试】视频标题 [1080P].mp4", name);
    }

    [Fact]
    public void BuildVideoFileName_IncludesEpisodeSuffix()
    {
        var episode = new EpisodeItem { Index = 2, Title = "分集名" };

        var name = FileNameSanitizer.BuildVideoFileName("视频标题", "720P", episode);

        Assert.Equal("视频标题 - P2 分集名 [720P].mp4", name);
    }

    [Fact]
    public void BuildVideoFileName_OmitsEmptyEpisodeTitle()
    {
        var name = FileNameSanitizer.BuildVideoFileName("视频标题", "720P", new EpisodeItem { Index = 3 });

        Assert.Equal("视频标题 - P3 [720P].mp4", name);
    }

    [Fact]
    public void BuildVideoFileName_SanitizesTitleAndEpisode()
    {
        var episode = new EpisodeItem { Index = 1, Title = "a/b:c" };

        var name = FileNameSanitizer.BuildVideoFileName("标题<>", "1080P+", episode);

        Assert.Equal("标题__ - P1 a_b_c [1080P+].mp4", name);
    }

    [Fact]
    public void BuildVideoFileName_OmitsLabelWhenEmpty()
    {
        Assert.Equal("视频标题.mp4", FileNameSanitizer.BuildVideoFileName("视频标题", null));
    }

    [Fact]
    public void BuildAudioFileName_UsesDefaultQualityLabel()
    {
        Assert.Equal("视频标题 [192K 高品质].m4a", FileNameSanitizer.BuildAudioFileName("视频标题"));
    }

    [Fact]
    public void BuildAudioFileName_UsesCustomLabel()
    {
        Assert.Equal("视频标题 [132K 标准].m4a", FileNameSanitizer.BuildAudioFileName("视频标题", "132K 标准"));
    }

    [Fact]
    public void BuildAudioFileName_IncludesEpisodeSuffix()
    {
        var episode = new EpisodeItem { Index = 5, Title = "尾声" };

        Assert.Equal(
            "视频标题 - P5 尾声 [192K 高品质].m4a",
            FileNameSanitizer.BuildAudioFileName("视频标题", null, episode));
    }

    [Fact]
    public void BuildCoverFileName_UsesCoverSuffix()
    {
        Assert.Equal("视频标题 - 封面.jpg", FileNameSanitizer.BuildCoverFileName("视频标题"));
        Assert.Equal("a_b - 封面.jpg", FileNameSanitizer.BuildCoverFileName("a/b"));
    }

    [Fact]
    public void ResolveUniquePath_ReturnsPlainPathWhenFree()
    {
        var path = FileNameSanitizer.ResolveUniquePath("downloads", "视频 [1080P].mp4", _ => false);

        Assert.Equal(Path.Combine("downloads", "视频 [1080P].mp4"), path);
    }

    [Fact]
    public void ResolveUniquePath_AppendsIncreasingSuffixes()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directory = Path.Combine("downloads", "nested");
        var fileName = "视频 [1080P].mp4";

        var first = FileNameSanitizer.ResolveUniquePath(directory, fileName, taken.Contains);
        taken.Add(first);

        var second = FileNameSanitizer.ResolveUniquePath(directory, fileName, taken.Contains);
        taken.Add(second);

        var third = FileNameSanitizer.ResolveUniquePath(directory, fileName, taken.Contains);

        Assert.Equal(Path.Combine(directory, fileName), first);
        Assert.Equal(Path.Combine(directory, "视频 [1080P] (1).mp4"), second);
        Assert.Equal(Path.Combine(directory, "视频 [1080P] (2).mp4"), third);
    }

    [Fact]
    public void ResolveUniquePath_ChecksRealFilesOnDisk()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bili-extractor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var fileName = "标题 [720P].mp4";

            var first = FileNameSanitizer.ResolveUniquePath(directory, fileName);
            File.WriteAllText(first, "x");

            var second = FileNameSanitizer.ResolveUniquePath(directory, fileName);
            File.WriteAllText(second, "x");

            var third = FileNameSanitizer.ResolveUniquePath(directory, fileName);

            Assert.Equal(Path.Combine(directory, fileName), first);
            Assert.Equal(Path.Combine(directory, "标题 [720P] (1).mp4"), second);
            Assert.Equal(Path.Combine(directory, "标题 [720P] (2).mp4"), third);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}