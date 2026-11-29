using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BiliExtractor.Core.Updates;

namespace BiliExtractor.Tests;

public class UpdateInstallerTests
{
    private static readonly string[] Required =
    {
        "BiliExtractor.Desktop.exe",
        "BiliExtractor.Desktop.dll",
        "tools/ffmpeg/win-x64/ffmpeg.exe",
        "updater/BiliExtractor.Updater.exe",
    };

    [Fact]
    public void Install_ReplacesPackageFilesAndKeepsUserFiles()
    {
        var root = NewTempDirectory();
        try
        {
            var target = Path.Combine(root, "app");
            Directory.CreateDirectory(target);
            foreach (var relative in Required)
            {
                WriteFile(target, relative, "old-" + relative);
            }

            WriteFile(target, "notes.txt", "user-data");
            var localData = Path.Combine(root, "local-app-data");
            WriteFile(localData, "credential.dpapi", "credential-data");

            var zip = CreateZip(root, "new-");
            var hash = HashFile(zip);
            var result = UpdateInstaller.Install(new UpdateInstallRequest(
                zip,
                hash,
                target,
                Path.Combine(root, "backup")));

            Assert.True(result.Success, result.Message);
            Assert.Equal("new-BiliExtractor.Desktop.exe", File.ReadAllText(Path.Combine(target, "BiliExtractor.Desktop.exe")));
            Assert.Equal("new-BiliExtractor.Desktop.dll", File.ReadAllText(Path.Combine(target, "BiliExtractor.Desktop.dll")));
            Assert.Equal("user-data", File.ReadAllText(Path.Combine(target, "notes.txt")));
            Assert.Equal("credential-data", File.ReadAllText(Path.Combine(localData, "credential.dpapi")));
            Assert.True(File.Exists(Path.Combine(result.BackupDirectory!, "manifest.json")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Install_HashMismatch_DoesNotChangeTarget()
    {
        var root = NewTempDirectory();
        try
        {
            var target = Path.Combine(root, "app");
            Directory.CreateDirectory(target);
            WriteFile(target, "BiliExtractor.Desktop.exe", "old");
            var zip = CreateZip(root, "new-");

            var result = UpdateInstaller.Install(new UpdateInstallRequest(
                zip,
                new string('0', 64),
                target,
                Path.Combine(root, "backup")));

            Assert.False(result.Success);
            Assert.Equal("old", File.ReadAllText(Path.Combine(target, "BiliExtractor.Desktop.exe")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Install_CopyFailure_RollsBackChangedFiles()
    {
        var root = NewTempDirectory();
        try
        {
            var target = Path.Combine(root, "app");
            Directory.CreateDirectory(target);
            foreach (var relative in Required)
            {
                WriteFile(target, relative, "old-" + relative);
            }

            WriteFile(target, "blocked.txt", "old-blocked");
            WriteFile(target, "user.dat", "user-data");
            var zip = CreateZip(root, "new-", "blocked.txt");
            var hash = HashFile(zip);
            var backup = Path.Combine(root, "backup");

            var result = UpdateInstaller.Install(
                new UpdateInstallRequest(zip, hash, target, backup),
                null,
                (source, destination) =>
                {
                    if (destination.EndsWith("blocked.txt", StringComparison.Ordinal))
                    {
                        throw new IOException("simulated copy failure");
                    }

                    File.Copy(source, destination, overwrite: true);
                });

            Assert.False(result.Success);
            Assert.True(result.RolledBack);
            Assert.Equal(
                "old-BiliExtractor.Desktop.exe",
                File.ReadAllText(Path.Combine(target, "BiliExtractor.Desktop.exe")));
            Assert.Equal("old-blocked", File.ReadAllText(Path.Combine(target, "blocked.txt")));
            Assert.Equal("user-data", File.ReadAllText(Path.Combine(target, "user.dat")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Rollback_RestoresOverwrittenFilesAndKeepsUserFiles()
    {
        var root = NewTempDirectory();
        try
        {
            var target = Path.Combine(root, "app");
            Directory.CreateDirectory(target);
            foreach (var relative in Required)
            {
                WriteFile(target, relative, "old-" + relative);
            }

            WriteFile(target, "user.dat", "user-data");
            var zip = CreateZip(root, "new-");
            var hash = HashFile(zip);
            var result = UpdateInstaller.Install(new UpdateInstallRequest(
                zip,
                hash,
                target,
                Path.Combine(root, "backup")));
            Assert.True(result.Success, result.Message);

            WriteFile(target, "BiliExtractor.Desktop.exe", "modified-after-install");
            var restored = UpdateInstaller.Rollback(target, result.BackupDirectory!);

            Assert.True(restored);
            Assert.Equal(
                "old-BiliExtractor.Desktop.exe",
                File.ReadAllText(Path.Combine(target, "BiliExtractor.Desktop.exe")));
            Assert.Equal("user-data", File.ReadAllText(Path.Combine(target, "user.dat")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string CreateZip(string directory, string prefix, params string[] extraFiles)
    {
        var zipPath = Path.Combine(directory, "package-" + Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var relative in Required.Concat(extraFiles))
        {
            var entry = archive.CreateEntry(relative, CompressionLevel.NoCompression);
            using var stream = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(prefix + relative);
            stream.Write(bytes);
        }

        return zipPath;
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void WriteFile(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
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