using System.Diagnostics;
using System.Runtime.InteropServices;
using BiliExtractor.Core.Updates;

namespace BiliExtractor.Updater;

internal static class Program
{
    private static readonly TimeSpan MainExitTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan DefaultHealthTimeout = TimeSpan.FromSeconds(60);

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

            if (!UpdateProcessGate.WaitForExit(options.WaitProcessId, MainExitTimeout, Log))
            {
                throw new InvalidOperationException("主程序未在更新器等待时间内退出，未修改任何文件。");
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

            var token = UpdateHealthProtocol.CreateToken();
            var healthFile = UpdateHealthProtocol.CreateHealthFilePath(token);
            TryDelete(healthFile);

            Process newProcess;
            try
            {
                newProcess = StartApplication(
                    options.TargetDirectory,
                    options.LaunchExecutable,
                    token,
                    healthFile);
            }
            catch (Exception ex)
            {
                Log($"新版本启动失败：{ex.Message}");
                TryDelete(healthFile);
                var restored = result.BackupDirectory is not null
                    && UpdateInstaller.Rollback(options.TargetDirectory, result.BackupDirectory, Log);
                ShowError(restored
                    ? $"新版本启动失败，已恢复旧版本。\n{ex.Message}"
                    : $"新版本启动失败，自动恢复也失败。请从备份目录手动恢复。\n{ex.Message}");
                TryStartOld(options);
                return 2;
            }

            using (newProcess)
            {
                if (!WaitForHealth(newProcess, healthFile, token, options.HealthTimeout, Log))
                {
                    KillProcess(newProcess, Log);
                    TryDelete(healthFile);
                    var restored = result.BackupDirectory is not null
                        && UpdateInstaller.Rollback(options.TargetDirectory, result.BackupDirectory, Log);
                    ShowError(restored
                        ? "新版本未能完成启动确认，已恢复旧版本并重新启动。"
                        : "新版本未能完成启动确认，自动恢复也失败。请从备份目录手动恢复。");
                    TryStartOld(options);
                    return 3;
                }

                TryDelete(healthFile);
                TryDelete(options.ZipPath);
                if (!string.IsNullOrWhiteSpace(result.BackupDirectory))
                {
                    TryDeleteDirectory(result.BackupDirectory);
                }

                Log("更新成功：新版本已完成启动健康确认，已清理更新包与旧备份。");
                return 0;
            }
        }
        catch (Exception ex)
        {
            Log($"更新器失败：{ex.Message}");
            ShowError($"更新失败：{ex.Message}");
            return 4;
        }
    }

    private static bool WaitForHealth(
        Process process,
        string healthFile,
        string token,
        TimeSpan timeout,
        Action<string> log)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (true)
        {
            var state = UpdateHealthCheck.Evaluate(
                UpdateHealthProtocol.TryReadSignal(healthFile),
                token,
                process.HasExited,
                DateTimeOffset.UtcNow >= deadline);

            switch (state)
            {
                case UpdateHealthState.Confirmed:
                    return true;

                case UpdateHealthState.ProcessExited:
                    log("新版本在启动确认前退出。");
                    return false;

                case UpdateHealthState.TimedOut:
                    log($"等待新版本启动确认超时（{timeout.TotalSeconds:0} 秒）。");
                    return false;
            }

            Thread.Sleep(250);
        }
    }

    private static void KillProcess(Process process, Action<string> log)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception ex)
        {
            log($"终止未确认的新版本进程失败：{ex.Message}");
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
        var healthTimeout = values.TryGetValue("health-timeout-seconds", out var timeoutText)
            && int.TryParse(timeoutText, out var timeoutSeconds)
            && timeoutSeconds > 0
            ? TimeSpan.FromSeconds(Math.Min(timeoutSeconds, 600))
            : DefaultHealthTimeout;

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
            logPath,
            healthTimeout);
    }

    private static string Required(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"缺少参数 --{key}。");

    private static Process StartApplication(
        string targetDirectory,
        string executable,
        string? healthToken = null,
        string? healthFile = null)
    {
        var launchPath = Path.Combine(targetDirectory, executable);
        if (!File.Exists(launchPath))
        {
            throw new FileNotFoundException("找不到主程序。", launchPath);
        }

        var startInfo = new ProcessStartInfo(launchPath)
        {
            WorkingDirectory = targetDirectory,
            UseShellExecute = false,
        };

        if (healthToken is not null && healthFile is not null)
        {
            startInfo.Environment[UpdateHealthProtocol.TokenEnvironmentVariable] = healthToken;
            startInfo.Environment[UpdateHealthProtocol.FileEnvironmentVariable] = healthFile;
        }
        else
        {
            startInfo.Environment.Remove(UpdateHealthProtocol.TokenEnvironmentVariable);
            startInfo.Environment.Remove(UpdateHealthProtocol.FileEnvironmentVariable);
        }

        return Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动主程序。");
    }

    private static void TryStartOld(UpdaterOptions options)
    {
        try
        {
            using var process = StartApplication(options.TargetDirectory, options.LaunchExecutable);
        }
        catch (Exception)
        {
            // 旧版本无法启动时保留错误提示
        }
    }

    private static void TryDelete(string path)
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
            // 临时文件留给系统清理
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }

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

    private static void ShowError(string message)
    {
        if (string.Equals(
            Environment.GetEnvironmentVariable("BILI_UPDATER_SILENT"),
            "1",
            StringComparison.Ordinal))
        {
            return;
        }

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
        string? LogPath,
        TimeSpan HealthTimeout);
}