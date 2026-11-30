using System.Diagnostics;
using BiliExtractor.Core.Updates;

namespace BiliExtractor.Tests;

public class UpdateHealthTests
{
    [Fact]
    public void MatchingSignal_IsConfirmed()
    {
        var token = UpdateHealthProtocol.CreateToken();
        var state = UpdateHealthCheck.Evaluate(token, token, processExited: false, timedOut: false);
        Assert.Equal(UpdateHealthState.Confirmed, state);
    }

    [Fact]
    public void MismatchedSignal_IsNotConfirmed()
    {
        var expected = UpdateHealthProtocol.CreateToken();
        var actual = UpdateHealthProtocol.CreateToken();

        var state = UpdateHealthCheck.Evaluate(actual, expected, processExited: false, timedOut: true);

        Assert.Equal(UpdateHealthState.TimedOut, state);
    }

    [Fact]
    public void ExitedBeforeConfirmation_IsReportedAsExited()
    {
        var expected = UpdateHealthProtocol.CreateToken();

        var state = UpdateHealthCheck.Evaluate(null, expected, processExited: true, timedOut: false);

        Assert.Equal(UpdateHealthState.ProcessExited, state);
    }

    [Fact]
    public void PendingSignal_RemainsPending()
    {
        var expected = UpdateHealthProtocol.CreateToken();

        var state = UpdateHealthCheck.Evaluate(null, expected, processExited: false, timedOut: false);

        Assert.Equal(UpdateHealthState.Pending, state);
    }

    [Fact]
    public void HealthToken_IsRandomHex()
    {
        var first = UpdateHealthProtocol.CreateToken();
        var second = UpdateHealthProtocol.CreateToken();

        Assert.True(UpdateHealthProtocol.IsValidToken(first));
        Assert.True(UpdateHealthProtocol.IsValidToken(second));
        Assert.NotEqual(first, second);
        Assert.False(UpdateHealthProtocol.IsValidToken("not-a-token"));
    }

    [Fact]
    public void ProcessGate_WaitsForProcessExit()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var marker = Path.Combine(Path.GetTempPath(), "bili-extractor-tests", Guid.NewGuid().ToString("N") + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        var script = $"Start-Sleep -Milliseconds 400; Set-Content -LiteralPath '{marker}' -Value done";
        using var process = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-Command", script },
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("无法启动测试进程。");

        try
        {
            var waited = UpdateProcessGate.WaitForExit(process.Id, TimeSpan.FromSeconds(10));

            Assert.True(waited);
            Assert.True(process.HasExited);
            Assert.True(File.Exists(marker));
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // 已退出
            }

            if (File.Exists(marker))
            {
                File.Delete(marker);
            }
        }
    }
}