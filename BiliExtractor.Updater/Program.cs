using System.Diagnostics;
using System.Runtime.InteropServices;
using BiliExtractor.Core.Updates;

namespace BiliExtractor.Updater;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var logPath = Path.Combine(Path.GetTempPath(), "BiliExtractorUpdate", "updater.log");
        void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.AppendAllText(logPath, $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}");
            }
            catch (Exception)
            {
                // 日志失败不影响更新
            }
        }

        try
        {
            var options = ParseArguments(args);
            logPath = options.LogPath ?? logPath;

            if (options.WaitProcessId > 0)
            {
                try
                {
                    using var process = Process.GetProcessById(options.WaitProcessId);
                    if (!process.WaitForExit(120_000))
                    {
                        throw new InvalidOperationException("等待主程序退出超时。");
                    }
                }
                catch (ArgumentException)
                {
                    // 主程序已经退出
                }
            }

            var request = new UpdateInstallRequest(
                options.ZipPath,
                options.Sha256,
                options.TargetDirectory,
                options.BackupDirectory,
                options.LaunchExecutable);

            var result = UpdateInstaller.Install(request, Log);
            if (!result.Success)
            {
                Log(result.Message);
                ShowError(result.Message);
                TryStartOld(options);
                return 1;
            }

            try
            {
                StartApplication(options.TargetDirectory, options.LaunchExecutable);
                Log("新版本已启动。");
                return 0;
            }
            catch (Exception ex)
            {
                Log($"新版本启动失败：{ex.Message}");
                var restored = result.BackupDirectory is not null
                    && UpdateInstaller.Rollback(options.TargetDirectory, result.BackupDirectory, Log);
                ShowError(restored
                    ? $"新版本启动失败，已恢复旧版本。\n{ex.Message}"
                    : $"新版本启动失败，自动恢复也失败。请从备份目录手动恢复。\n{ex.Message}");
                TryStartOld(options);
                return 2;
            }
        }
        catch (Exception ex)
        {
            Log($"更新器失败：{ex.Message}");
            ShowError($"更新失败：{ex.Message}");
            return 3;
        }
    }

    private static UpdaterOptions ParseArguments(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index++)
        {
            var key = args[index];
            if (!key.StartsWith("--", StringComparison.Ordinal) || index + 1 >= args.Length)
            {
                continue;
            }

            values[key[2..]] = args[++index];
        }

        var zip = Required(values, "zip");
        var sha = Required(values, "sha");
        var target = Required(values, "target");
        var backup = Required(values, "backup");
        var launch = values.TryGetValue("launch", out var launchValue)
            ? launchValue
            : "BiliExtractor.Desktop.exe";
        var waitPid = values.TryGetValue("wait-pid", out var pidText)
            && int.TryParse(pidText, out var pid)
            ? pid
            : 0;
        var logPath = values.TryGetValue("log", out var logValue) ? logValue : null;

        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("SHA256 参数无效。");
        }

        return new UpdaterOptions(
            Path.GetFullPath(zip),
            sha,
            Path.GetFullPath(target),
            Path.GetFullPath(backup),
            launch,
            waitPid,
            logPath);
    }

    private static string Required(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"缺少参数 --{key}。");

    private static void StartApplication(string targetDirectory, string executable)
    {
        var launchPath = Path.Combine(targetDirectory, executable);
        if (!File.Exists(launchPath))
        {
            throw new FileNotFoundException("找不到主程序。", launchPath);
        }

        Process.Start(new ProcessStartInfo(launchPath)
        {
            WorkingDirectory = targetDirectory,
            UseShellExecute = true,
        });
    }

    private static void TryStartOld(UpdaterOptions options)
    {
        try
        {
            StartApplication(options.TargetDirectory, options.LaunchExecutable);
        }
        catch (Exception)
        {
            // 旧版本无法启动时保留错误提示
        }
    }

    private static void ShowError(string message)
    {
        try
        {
            MessageBox(IntPtr.Zero, message, "哔哩提取器更新", 0x00000010);
        }
        catch (Exception)
        {
            // 无桌面会话时仅保留日志
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    private sealed record UpdaterOptions(
        string ZipPath,
        string Sha256,
        string TargetDirectory,
        string BackupDirectory,
        string LaunchExecutable,
        int WaitProcessId,
        string? LogPath);
}
