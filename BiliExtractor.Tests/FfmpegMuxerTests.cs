using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Security;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class FfmpegMuxerTests
{
    [Fact]
    public void BuildArguments_UsesArrayArgumentsWithCopyAndMaps()
    {
        var args = FfmpegMuxer.BuildArguments("video.m4s", "audio.m4s", "output.mp4.tmp");
        var list = args.ToList();

        Assert.Contains("-nostdin", args);
        var copyIndex = list.IndexOf("-c");
        Assert.True(copyIndex >= 0 && list[copyIndex + 1] == "copy");
        var mapIndex = list.IndexOf("-map");
        Assert.True(mapIndex >= 0 && list[mapIndex + 1] == "0:v:0");
        Assert.Contains("1:a:0", args);
        Assert.Equal("output.mp4.tmp", args[^1]);
        Assert.Equal("video.m4s", list[list.IndexOf("-i") + 1]);
    }

    [Fact]
    public async Task Mux_Success_MovesOutputAndRemovesTemporaryFile()
    {
        var directory = NewTempDirectory();
        try
        {
            var (muxer, runner, video, audio, output) = CreateMuxer(directory);
            runner.Handler = (_, args, _, _) =>
            {
                File.WriteAllText(args[^1], "mp4");
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            };

            await muxer.MuxAsync(video, audio, output);

            Assert.True(File.Exists(output));
            Assert.Equal("mp4", await File.ReadAllTextAsync(output));
            Assert.False(File.Exists(output + ".tmp"));
            var call = Assert.Single(runner.Calls);
            Assert.EndsWith("ffmpeg-fake.exe", call.FileName);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Mux_NonZeroExit_ThrowsMuxErrorAndCleansTemporaryFile()
    {
        var directory = NewTempDirectory();
        try
        {
            var (muxer, runner, video, audio, output) = CreateMuxer(directory);
            runner.Handler = (_, args, _, _) =>
            {
                File.WriteAllText(args[^1], "partial");
                return Task.FromResult(new ProcessResult(1, string.Empty, "boom\nsecond line"));
            };

            var exception = await Assert.ThrowsAsync<BiliException>(() => muxer.MuxAsync(video, audio, output));

            Assert.Equal(BiliErrorKind.Mux, exception.Kind);
            Assert.Contains("boom", exception.Message);
            Assert.False(File.Exists(output));
            Assert.False(File.Exists(output + ".tmp"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Mux_Cancellation_PropagatesAndCleansTemporaryFile()
    {
        var directory = NewTempDirectory();
        try
        {
            var (muxer, runner, video, audio, output) = CreateMuxer(directory);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            runner.Handler = async (_, args, _, cancellationToken) =>
            {
                await File.WriteAllTextAsync(args[^1], "partial", cancellationToken);
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return new ProcessResult(0, string.Empty, string.Empty);
            };

            using var cts = new CancellationTokenSource();
            var muxTask = muxer.MuxAsync(video, audio, output, cts.Token);

            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => muxTask);
            Assert.False(File.Exists(output + ".tmp"));
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Mux_MissingConfiguredExecutable_ThrowsMuxError()
    {
        var directory = NewTempDirectory();
        try
        {
            var video = Path.Combine(directory, "v.m4s");
            var audio = Path.Combine(directory, "a.m4s");
            await File.WriteAllTextAsync(video, "v");
            await File.WriteAllTextAsync(audio, "a");

            var muxer = new FfmpegMuxer(
                new FakeProcessRunner(),
                Path.Combine(directory, "missing-ffmpeg"));

            var exception = await Assert.ThrowsAsync<BiliException>(
                () => muxer.MuxAsync(video, audio, Path.Combine(directory, "out.mp4")));

            Assert.Equal(BiliErrorKind.Mux, exception.Kind);
            Assert.Contains("不存在", exception.Message);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Mux_MissingInputFile_ThrowsMuxError()
    {
        var directory = NewTempDirectory();
        try
        {
            var muxer = new FfmpegMuxer(new FakeProcessRunner(), CreateFakeExecutable(directory));

            var exception = await Assert.ThrowsAsync<BiliException>(
                () => muxer.MuxAsync(
                    Path.Combine(directory, "missing.m4s"),
                    Path.Combine(directory, "missing2.m4s"),
                    Path.Combine(directory, "out.mp4")));

            Assert.Equal(BiliErrorKind.Mux, exception.Kind);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Locator_FindsExplicitExecutable()
    {
        var directory = NewTempDirectory();
        try
        {
            var executable = CreateFakeExecutable(directory);

            Assert.Equal(executable, FfmpegLocator.Find(executable));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RemuxAudio_WhenFfmpegSucceeds_RemuxesAndDeletesPart()
    {
        var directory = NewTempDirectory();
        try
        {
            var input = Path.Combine(directory, "track.m4a.part");
            var output = Path.Combine(directory, "track.m4a");
            await File.WriteAllTextAsync(input, "raw-fmp4");

            var runner = new FakeProcessRunner
            {
                Handler = (_, args, _, _) =>
                {
                    File.WriteAllText(args[^1], "remuxed-m4a");
                    return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
                },
            };
            var muxer = new FfmpegMuxer(runner, CreateFakeExecutable(directory));

            await muxer.RemuxAudioAsync(input, output);

            Assert.True(File.Exists(output));
            Assert.Equal("remuxed-m4a", await File.ReadAllTextAsync(output));
            Assert.False(File.Exists(input));
            Assert.Single(runner.Calls);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RemuxAudio_WhenFfmpegMissing_FallsBackToMovingRawStream()
    {
        var directory = NewTempDirectory();
        try
        {
            var input = Path.Combine(directory, "track.m4a.part");
            var output = Path.Combine(directory, "track.m4a");
            await File.WriteAllTextAsync(input, "raw-fmp4");

            var runner = new FakeProcessRunner();
            var muxer = new FfmpegMuxer(runner, Path.Combine(directory, "missing-ffmpeg.exe"));

            await muxer.RemuxAudioAsync(input, output);

            Assert.True(File.Exists(output));
            Assert.Equal("raw-fmp4", await File.ReadAllTextAsync(output));
            Assert.False(File.Exists(input));
            Assert.Empty(runner.Calls);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static (FfmpegMuxer Muxer, FakeProcessRunner Runner, string Video, string Audio, string Output)
        CreateMuxer(string directory)
    {
        var video = Path.Combine(directory, "video.m4s");
        var audio = Path.Combine(directory, "audio.m4s");
        File.WriteAllText(video, "video");
        File.WriteAllText(audio, "audio");

        var runner = new FakeProcessRunner();
        var muxer = new FfmpegMuxer(runner, CreateFakeExecutable(directory));
        return (muxer, runner, video, audio, Path.Combine(directory, "output.mp4"));
    }

    private static string CreateFakeExecutable(string directory)
    {
        var path = Path.Combine(directory, "ffmpeg-fake.exe");
        File.WriteAllText(path, string.Empty);
        return path;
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