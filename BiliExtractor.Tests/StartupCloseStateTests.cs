using BiliExtractor.Desktop.Services;

namespace BiliExtractor.Tests;

public class StartupCloseStateTests
{
    [Fact]
    public void CanceledClose_DoesNotCancelStartupToken()
    {
        using var state = new StartupCloseState();

        var confirmed = state.ConfirmCloseIf(cancelRequested: true);

        Assert.False(confirmed);
        Assert.False(state.CloseConfirmed);
        Assert.False(state.Token.IsCancellationRequested);
        Assert.True(state.CanConfirmHealth);
    }

    [Fact]
    public void NormalClose_CancelsStartupToken()
    {
        using var state = new StartupCloseState();

        var confirmed = state.ConfirmCloseIf(cancelRequested: false);

        Assert.True(confirmed);
        Assert.True(state.CloseConfirmed);
        Assert.True(state.Token.IsCancellationRequested);
        Assert.False(state.CanConfirmHealth);
    }

    [Fact]
    public async Task NormalCloseDuringInitialization_DoesNotConfirmHealth()
    {
        using var state = new StartupCloseState();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signals = 0;

        var run = StartupHealthCoordinator.RunAsync(
            async () =>
            {
                started.TrySetResult();
                await gate.Task;
            },
            () => state.CanConfirmHealth,
            () => signals++,
            cancellationToken: state.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(state.ConfirmCloseIf(cancelRequested: false));
        gate.SetResult();

        Assert.False(await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, signals);
    }

    [Fact]
    public async Task CanceledClose_ThenInitializationCompletes_ConfirmsHealth()
    {
        using var state = new StartupCloseState();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signals = 0;

        var run = StartupHealthCoordinator.RunAsync(
            async () =>
            {
                started.TrySetResult();
                await gate.Task;
            },
            () => state.CanConfirmHealth,
            () => signals++,
            cancellationToken: state.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(state.ConfirmCloseIf(cancelRequested: true));
        gate.SetResult();

        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, signals);
    }
}