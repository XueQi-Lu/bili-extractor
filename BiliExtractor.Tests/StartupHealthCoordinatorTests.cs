using BiliExtractor.Desktop.Services;

namespace BiliExtractor.Tests;

public class StartupHealthCoordinatorTests
{
    [Fact]
    public async Task Signal_IsSentOnlyAfterInitializationCompletes()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signals = 0;

        var run = StartupHealthCoordinator.RunAsync(
            async () =>
            {
                started.TrySetResult();
                await gate.Task;
            },
            () => true,
            () => signals++);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, signals);

        gate.SetResult();
        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, signals);
    }

    [Fact]
    public async Task Signal_IsNotSentWhenInitializationThrows()
    {
        var signals = 0;

        var result = await StartupHealthCoordinator.RunAsync(
            () => throw new InvalidOperationException("startup failed"),
            () => true,
            () => signals++);

        Assert.False(result);
        Assert.Equal(0, signals);
    }

    [Fact]
    public async Task Signal_IsNotSentWhenStartupIsCanceled()
    {
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signals = 0;

        var run = StartupHealthCoordinator.RunAsync(
            async () =>
            {
                started.TrySetResult();
                await gate.Task;
            },
            () => true,
            () => signals++,
            cancellationToken: cts.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        gate.SetResult();

        Assert.False(await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, signals);
    }

    [Fact]
    public async Task Signal_IsNotSentWhenWindowCannotConfirm()
    {
        var signals = 0;

        var result = await StartupHealthCoordinator.RunAsync(
            () => Task.CompletedTask,
            () => false,
            () => signals++);

        Assert.False(result);
        Assert.Equal(0, signals);
    }

    [Fact]
    public async Task AfterConfirm_StartsOnlyAfterSignal()
    {
        var order = new List<string>();

        var result = await StartupHealthCoordinator.RunAsync(
            () => Task.CompletedTask,
            () => true,
            () => order.Add("health"),
            () => order.Add("update-check"));

        Assert.True(result);
        Assert.Equal(new[] { "health", "update-check" }, order);
    }
}