using System.Runtime.InteropServices;

namespace BiliExtractor.Core.Downloading;

public static class FfmpegLocator
{
    public const string EnvironmentVariable = "BILI_EXTRACTOR_FFMPEG";

    public static string? Find(string? explicitPath = null)
    {
        foreach (var candidate in Candidates(explicitPath))
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return FindOnPath();
    }

    public static IReadOnlyList<string> GetExecutableNames()
        => OperatingSystem.IsWindows()
            ? new[] { "ffmpeg.exe", "ffmpeg" }
            : new[] { "ffmpeg" };

    private static IEnumerable<string> Candidates(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            yield return explicitPath;
        }

        foreach (var variable in new[] { EnvironmentVariable, "FFMPEG_PATH" })
        {
            var configured = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                yield return configured;
            }
        }

        var executableNames = GetExecutableNames();
        var runtimeIdentifier = RuntimeIdentifier();

        foreach (var root in SearchRoots())
        {
            foreach (var name in executableNames)
            {
                yield return Path.Combine(root, name);
                yield return Path.Combine(root, "tools", name);

                if (runtimeIdentifier is not null)
                {
                    yield return Path.Combine(root, "ffmpeg", runtimeIdentifier, name);
                    yield return Path.Combine(root, "tools", "ffmpeg", runtimeIdentifier, name);
                }

                yield return Path.Combine(root, "ffmpeg", name);
                yield return Path.Combine(root, "tools", "ffmpeg", name);
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var appDataFfmpeg = Path.Combine(localAppData, "BiliExtractor", "ffmpeg");
            foreach (var name in executableNames)
            {
                yield return Path.Combine(appDataFfmpeg, name);
                if (runtimeIdentifier is not null)
                {
                    yield return Path.Combine(appDataFfmpeg, runtimeIdentifier, name);
                }
            }
        }

        var legacyPackage = LegacyInstallerPackage();
        if (legacyPackage is not null)
        {
            foreach (var root in LegacySearchRoots())
            {
                foreach (var name in executableNames)
                {
                    yield return Path.Combine(
                        root,
                        "node_modules",
                        "@ffmpeg-installer",
                        legacyPackage,
                        name);
                }
            }
        }
    }

    private static IEnumerable<string> SearchRoots()
    {
        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
        {
            yield return AppContext.BaseDirectory;
        }

        if (!string.IsNullOrWhiteSpace(Environment.CurrentDirectory))
        {
            yield return Environment.CurrentDirectory;
        }
    }

    private static IEnumerable<string> LegacySearchRoots()
    {
        foreach (var start in SearchRoots())
        {
            var directory = start.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (var depth = 0; depth < 10 && !string.IsNullOrEmpty(directory); depth++)
            {
                yield return directory;
                directory = Directory.GetParent(directory)?.FullName ?? string.Empty;
            }
        }
    }

    private static string? RuntimeIdentifier()
    {
        var architecture = RuntimeInformation.ProcessArchitecture;

        if (OperatingSystem.IsWindows())
        {
            return architecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.X86 => "win-x86",
                Architecture.Arm64 => "win-arm64",
                _ => null,
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            return architecture switch
            {
                Architecture.Arm64 => "osx-arm64",
                Architecture.X64 => "osx-x64",
                _ => null,
            };
        }

        if (OperatingSystem.IsLinux())
        {
            return architecture switch
            {
                Architecture.X64 => "linux-x64",
                Architecture.Arm64 => "linux-arm64",
                Architecture.Arm => "linux-arm",
                _ => null,
            };
        }

        return null;
    }

    private static string? LegacyInstallerPackage()
    {
        var architecture = RuntimeInformation.ProcessArchitecture;

        if (OperatingSystem.IsWindows())
        {
            return architecture switch
            {
                Architecture.X64 => "win32-x64",
                Architecture.X86 => "win32-ia32",
                Architecture.Arm64 => "win32-arm64",
                _ => null,
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            return architecture switch
            {
                Architecture.Arm64 => "darwin-arm64",
                Architecture.X64 => "darwin-x64",
                _ => null,
            };
        }

        if (OperatingSystem.IsLinux())
        {
            return architecture switch
            {
                Architecture.X64 => "linux-x64",
                Architecture.Arm64 => "linux-arm64",
                Architecture.Arm => "linux-arm",
                _ => null,
            };
        }

        return null;
    }

    private static string? FindOnPath()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var names = GetExecutableNames();
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(directory.Trim(), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}