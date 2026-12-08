using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace BiliExtractor.Core.Updates;

public sealed record UpdateInstallRequest(
    string ZipPath,
    string ExpectedSha256,
    string TargetDirectory,
    string BackupDirectory,
    string LaunchExecutable = "BiliExtractor.Desktop.exe");

public sealed record UpdateInstallResult(
    bool Success,
    bool RolledBack,
    string Message,
    string? BackupDirectory);

internal sealed record UpdatePackageLimits(
    long MaxZipBytes,
    long MaxExtractedBytes,
    int MaxEntries)
{
    public static readonly UpdatePackageLimits Default = new(
        MaxZipBytes: 1024L * 1024 * 1024,
        MaxExtractedBytes: 2L * 1024 * 1024 * 1024,
        MaxEntries: 5000);
}

public static class UpdateInstaller
{
    private static readonly string[] RequiredFiles =
    {
        "BiliExtractor.Desktop.exe",
        "BiliExtractor.Desktop.dll",
        "tools/ffmpeg/win-x64/ffmpeg.exe",
        "updater/BiliExtractor.Updater.exe",
    };

    public static bool VerifyPackageHash(string zipPath, string expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256) || expectedSha256.Length != 64)
        {
            return false;
        }

        using var stream = File.OpenRead(zipPath);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    public static UpdateInstallResult Install(
        UpdateInstallRequest request,
        Action<string>? log = null)
        => Install(
            request,
            log,
            (source, destination) => CopyFileWithRetry(source, destination),
            UpdatePackageLimits.Default);

    internal static UpdateInstallResult Install(
        UpdateInstallRequest request,
        Action<string>? log,
        Action<string, string> copyFile,
        UpdatePackageLimits? limits = null)
    {
        limits ??= UpdatePackageLimits.Default;
        ArgumentNullException.ThrowIfNull(request);
        if (!File.Exists(request.ZipPath))
        {
            return new UpdateInstallResult(false, false, "更新包不存在。", null);
        }

        if (!Directory.Exists(request.TargetDirectory))
        {
            return new UpdateInstallResult(false, false, "目标程序目录不存在。", null);
        }

        if (new FileInfo(request.ZipPath).Length > limits.MaxZipBytes)
        {
            return new UpdateInstallResult(false, false, "更新包体积超过允许上限，未修改任何文件。", null);
        }

        if (!VerifyPackageHash(request.ZipPath, request.ExpectedSha256))
        {
            return new UpdateInstallResult(false, false, "更新包 SHA256 校验失败，未修改任何文件。", null);
        }

        var archiveError = ValidateArchive(request.ZipPath, limits);
        if (archiveError is not null)
        {
            return new UpdateInstallResult(false, false, archiveError, null);
        }

        var target = Path.GetFullPath(request.TargetDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var backup = Path.GetFullPath(request.BackupDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(backup, target, StringComparison.OrdinalIgnoreCase)
            || backup.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateInstallResult(false, false, "备份目录不能与程序目录相同或位于程序目录内。", null);
        }

        var staging = Path.Combine(
            Path.GetTempPath(),
            "BiliExtractorUpdate",
            "staging-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(staging);
            var extractError = ExtractArchiveWithLimits(request.ZipPath, staging, limits);
            if (extractError is not null)
            {
                return new UpdateInstallResult(false, false, extractError, null);
            }

            var root = ResolvePackageRoot(staging);

            foreach (var relative in RequiredFiles)
            {
                if (!File.Exists(Path.Combine(root, relative)))
                {
                    return new UpdateInstallResult(
                        false,
                        false,
                        $"更新包缺少必要文件：{relative}",
                        null);
                }
            }

            var files = Directory
                .EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path))
                .ToArray();

            var backupFiles = Path.Combine(backup, "files");
            Directory.CreateDirectory(backupFiles);

            var overwritten = new List<string>();
            var created = new List<string>();

            foreach (var relative in files)
            {
                var targetPath = Path.Combine(target, relative);
                if (Directory.Exists(targetPath))
                {
                    return new UpdateInstallResult(
                        false,
                        false,
                        $"目标位置被目录占用，未完成更新：{relative}",
                        null);
                }

                if (File.Exists(targetPath))
                {
                    var backupPath = Path.Combine(backupFiles, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Copy(targetPath, backupPath, overwrite: true);
                    overwritten.Add(relative);
                }
                else
                {
                    created.Add(relative);
                }
            }

            var manifest = new BackupManifest(overwritten, created);
            File.WriteAllText(
                Path.Combine(backup, "manifest.json"),
                JsonSerializer.Serialize(manifest));

            log?.Invoke($"备份完成：{overwritten.Count} 个文件，准备替换 {files.Length} 个文件。");

            foreach (var relative in files)
            {
                var source = Path.Combine(root, relative);
                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                copyFile(source, destination);
                log?.Invoke($"替换：{relative}");
            }

            if (!File.Exists(Path.Combine(target, request.LaunchExecutable)))
            {
                throw new IOException("替换后缺少主程序。");
            }

            return new UpdateInstallResult(
                true,
                false,
                "更新文件替换完成。",
                backup);
        }
        catch (Exception ex)
        {
            log?.Invoke($"更新替换失败：{ex.Message}");
            var rolledBack = Rollback(target, backup, log);
            return new UpdateInstallResult(
                false,
                rolledBack,
                rolledBack
                    ? $"更新失败，已恢复旧版本：{ex.Message}"
                    : $"更新失败，自动恢复也失败，请从备份目录手动恢复：{ex.Message}",
                backup);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    public static bool Rollback(string targetDirectory, string backupDirectory, Action<string>? log = null)
    {
        var manifestPath = Path.Combine(backupDirectory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return false;
        }

        BackupManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
        }
        catch (JsonException)
        {
            return false;
        }

        if (manifest is null)
        {
            return false;
        }

        var target = Path.GetFullPath(targetDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var backupFiles = Path.Combine(backupDirectory, "files");

        try
        {
            foreach (var relative in manifest.Created)
            {
                if (!IsSafeRelativePath(relative))
                {
                    continue;
                }

                var path = Path.Combine(target, relative);
                if (File.Exists(path))
                {
                    DeleteFileWithRetry(path);
                }
            }

            foreach (var relative in manifest.Overwritten)
            {
                if (!IsSafeRelativePath(relative))
                {
                    continue;
                }

                var source = Path.Combine(backupFiles, relative);
                var destination = Path.Combine(target, relative);
                if (!File.Exists(source))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                CopyFileWithRetry(source, destination);
            }

            log?.Invoke("旧版本文件已恢复。");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"恢复旧版本失败：{ex.Message}");
            return false;
        }
    }

    private static string? ExtractArchiveWithLimits(
        string zipPath,
        string stagingDirectory,
        UpdatePackageLimits limits)
    {
        var stagingRoot = Path.GetFullPath(stagingDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var extractedBytes = 0L;
        var buffer = new byte[81920];

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (!IsSafeEntryName(entry.FullName))
            {
                return $"更新包包含不安全的路径：{entry.FullName}";
            }

            var destinationPath = Path.GetFullPath(Path.Combine(stagingDirectory, entry.FullName));
            if (!destinationPath.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
            {
                return $"更新包包含越界路径：{entry.FullName}";
            }

            if (entry.FullName.EndsWith("/", StringComparison.Ordinal)
                || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            using var entryStream = entry.Open();
            using var output = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                buffer.Length);

            while (true)
            {
                var read = entryStream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                extractedBytes += read;
                if (extractedBytes > limits.MaxExtractedBytes)
                {
                    return "更新包实际解压体积超过允许上限，未修改任何文件。";
                }

                output.Write(buffer, 0, read);
            }
        }

        return null;
    }

    private static void CopyFileWithRetry(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(150 * (attempt + 1));
            }
        }
    }

    private static void DeleteFileWithRetry(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(150 * (attempt + 1));
            }
        }
    }

    private static string? ValidateArchive(string zipPath, UpdatePackageLimits limits)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var count = 0;
            var totalBytes = 0L;

            foreach (var entry in archive.Entries)
            {
                count++;
                if (count > limits.MaxEntries)
                {
                    return "更新包文件数量超过允许上限，未修改任何文件。";
                }

                if (!IsSafeEntryName(entry.FullName))
                {
                    return $"更新包包含不安全的路径：{entry.FullName}";
                }

                totalBytes = checked(totalBytes + entry.Length);
                if (totalBytes > limits.MaxExtractedBytes)
                {
                    return "更新包解压后体积超过允许上限，未修改任何文件。";
                }
            }

            return null;
        }
        catch (OverflowException)
        {
            return "更新包解压后体积超过允许上限，未修改任何文件。";
        }
        catch (InvalidDataException)
        {
            return "更新包不是有效的 ZIP 文件，未修改任何文件。";
        }
        catch (IOException)
        {
            return "无法读取更新包，未修改任何文件。";
        }
    }

    private static bool IsSafeEntryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var normalized = name.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal)
            || normalized.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0)
            {
                continue;
            }

            var trimmed = segment.TrimEnd(' ', '.');
            if (trimmed.Length == 0 || trimmed.Equals("..", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string ResolvePackageRoot(string staging)
    {
        if (File.Exists(Path.Combine(staging, "BiliExtractor.Desktop.exe")))
        {
            return staging;
        }

        var directories = Directory.GetDirectories(staging);
        if (directories.Length == 1
            && File.Exists(Path.Combine(directories[0], "BiliExtractor.Desktop.exe")))
        {
            return directories[0];
        }

        return staging;
    }

    private static bool IsSafeRelativePath(string relative)
        => !string.IsNullOrWhiteSpace(relative)
            && !Path.IsPathRooted(relative)
            && !relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part == "..");

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录留给系统清理
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }

    private sealed record BackupManifest(
        IReadOnlyList<string> Overwritten,
        IReadOnlyList<string> Created);
}