using BiliExtractor.Core.Models;
using BiliExtractor.Core.Security;

namespace BiliExtractor.Core.Downloading;

public interface IFfmpegMuxer
{
    Task MuxAsync(
        string videoPath,
        string audioPath,
        string outputPath,
        CancellationToken cancellationToken = default);

    Task RemuxAudioAsync(
        string inputPath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        File.Move(inputPath, outputPath, overwrite: true);
        return Task.CompletedTask;
    }
}

public sealed class FfmpegMuxer : IFfmpegMuxer
{
    private readonly IProcessRunner _runner;
    private readonly string? _configuredPath;

    public FfmpegMuxer(IProcessRunner? processRunner = null, string? executablePath = null)
    {
        _runner = processRunner ?? new ProcessRunner();
        _configuredPath = executablePath;
    }

    public async Task MuxAsync(
        string videoPath,
        string audioPath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(videoPath) || !File.Exists(audioPath))
        {
            throw new BiliException(BiliErrorKind.Mux, "合并所需的视频或音频文件不存在。");
        }

        var executable = ResolveExecutable();
        var temporaryPath = outputPath + ".tmp";
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            var result = await _runner
                .RunAsync(executable, BuildArguments(videoPath, audioPath, temporaryPath), null, cancellationToken)
                .ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                throw new BiliException(
                    BiliErrorKind.Mux,
                    $"ffmpeg 合并失败：{DescribeFailure(result.StandardError)}");
            }

            File.Move(temporaryPath, outputPath, overwrite: true);
        }
        finally
        {
            DeleteIfExists(temporaryPath);
        }
    }

    public async Task RemuxAudioAsync(
        string inputPath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(inputPath))
        {
            throw new BiliException(BiliErrorKind.Mux, "重封装所需的音频文件不存在。");
        }

        var executable = TryResolveExecutable();
        if (executable is null)
        {
            File.Move(inputPath, outputPath, overwrite: true);
            return;
        }

        var temporaryPath = outputPath + ".tmp";
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            var result = await _runner
                .RunAsync(executable, BuildAudioRemuxArguments(inputPath, temporaryPath), null, cancellationToken)
                .ConfigureAwait(false);

            if (result.ExitCode == 0 && File.Exists(temporaryPath))
            {
                File.Move(temporaryPath, outputPath, overwrite: true);
                DeleteIfExists(inputPath);
                return;
            }

            // 个别特殊编码无法无损重封装时保留原始下载流，避免音频提取失败。
            File.Move(inputPath, outputPath, overwrite: true);
        }
        finally
        {
            DeleteIfExists(temporaryPath);
        }
    }

    public static IReadOnlyList<string> BuildArguments(string videoPath, string audioPath, string outputPath)
        => new[]
        {
            "-y",
            "-hide_banner",
            "-loglevel", "error",
            "-nostdin",
            "-i", videoPath,
            "-i", audioPath,
            "-map", "0:v:0",
            "-map", "1:a:0",
            "-c", "copy",
            "-strict", "-2",
            "-movflags", "+faststart",
            "-f", "mp4",
            outputPath,
        };

    public static IReadOnlyList<string> BuildAudioRemuxArguments(string inputPath, string outputPath)
    {
        var isFlac = outputPath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)
            || outputPath.EndsWith(".flac.tmp", StringComparison.OrdinalIgnoreCase);

        if (isFlac)
        {
            return new[]
            {
                "-y",
                "-hide_banner",
                "-loglevel", "error",
                "-nostdin",
                "-i", inputPath,
                "-vn",
                "-c", "copy",
                "-f", "flac",
                outputPath,
            };
        }

        return new[]
        {
            "-y",
            "-hide_banner",
            "-loglevel", "error",
            "-nostdin",
            "-i", inputPath,
            "-vn",
            "-c", "copy",
            "-strict", "-2",
            "-movflags", "+faststart",
            "-f", "mp4",
            outputPath,
        };
    }

    private string? TryResolveExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_configuredPath))
        {
            return File.Exists(_configuredPath) ? _configuredPath : null;
        }

        return FfmpegLocator.Find();
    }

    private string ResolveExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_configuredPath))
        {
            if (!File.Exists(_configuredPath))
            {
                throw new BiliException(BiliErrorKind.Mux, $"配置的 ffmpeg 路径不存在：{_configuredPath}");
            }

            return _configuredPath;
        }

        return FfmpegLocator.Find()
            ?? throw new BiliException(
                BiliErrorKind.Mux,
                "未找到 ffmpeg。请安装后加入 PATH，或通过环境变量 BILI_EXTRACTOR_FFMPEG 指定路径。");
    }

    private static string DescribeFailure(string standardError)
    {
        var lines = standardError
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .TakeLast(3)
            .ToArray();

        return lines.Length > 0 ? string.Join(" ", lines) : "未知错误";
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 进程仍在占用时交给上层重试清理
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }
}