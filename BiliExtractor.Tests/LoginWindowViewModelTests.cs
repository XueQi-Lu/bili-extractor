using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class LoginWindowViewModelTests
{
    [Fact]
    public async Task OldPollSuccess_AfterRefresh_IsIgnored()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        var qrKeys = new Queue<string>(new[] { "old", "new" });
        api.CreateLoginQrHandler = _ => Task.FromResult(new LoginQrSession
        {
            QrCodeKey = qrKeys.Dequeue(),
            LoginUrl = "https://example.test/login",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        });
        var oldStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.PollLoginHandler = async (key, _) =>
        {
            if (key == "old")
            {
                oldStarted.TrySetResult();
                await oldGate.Task;
                return new LoginPollResult { Status = LoginPollStatus.Succeeded, User = new BiliUser { Name = "Old" } };
            }

            newStarted.TrySetResult();
            await newGate.Task;
            return new LoginPollResult { Status = LoginPollStatus.Succeeded, User = new BiliUser { Name = "New" } };
        };
        var completed = new List<BiliUser?>();
        var viewModel = new LoginWindowViewModel(
            session,
            new StubDesktopWindowService(),
            _ => null,
            TimeSpan.FromHours(1));
        viewModel.Completed += user => completed.Add(user);

        await viewModel.RefreshQrCommand.ExecuteAsync(null);
        var oldPoll = viewModel.PollOnceAsync();
        await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await viewModel.RefreshQrCommand.ExecuteAsync(null);
        oldGate.SetResult();
        await oldPoll.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(completed);
        Assert.Equal("请使用 B 站手机客户端扫码", viewModel.StatusText);

        var newPoll = viewModel.PollOnceAsync();
        await newStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        newGate.SetResult();
        await newPoll.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(completed);
        Assert.Equal("New", completed[0]?.Name);

        viewModel.Dispose();
    }

    [Fact]
    public async Task OldPollFailure_AfterRefresh_DoesNotOverwriteNewState()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        var qrKeys = new Queue<string>(new[] { "old", "new" });
        api.CreateLoginQrHandler = _ => Task.FromResult(new LoginQrSession
        {
            QrCodeKey = qrKeys.Dequeue(),
            LoginUrl = "https://example.test/login",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        });
        var oldStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.PollLoginHandler = async (key, _) =>
        {
            if (key == "old")
            {
                oldStarted.TrySetResult();
                await oldGate.Task;
                throw new BiliException(BiliErrorKind.Network, "旧轮询失败");
            }

            return new LoginPollResult { Status = LoginPollStatus.Waiting };
        };
        var viewModel = new LoginWindowViewModel(
            session,
            new StubDesktopWindowService(),
            _ => null,
            TimeSpan.FromHours(1));

        await viewModel.RefreshQrCommand.ExecuteAsync(null);
        var oldPoll = viewModel.PollOnceAsync();
        await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await viewModel.RefreshQrCommand.ExecuteAsync(null);
        oldGate.SetResult();
        await oldPoll.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("请使用 B 站手机客户端扫码", viewModel.StatusText);

        viewModel.Dispose();
    }

    [Fact]
    public async Task Dispose_WhilePolling_StopsAllSessionUpdates()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        api.CreateLoginQrHandler = _ => Task.FromResult(new LoginQrSession
        {
            QrCodeKey = "qr",
            LoginUrl = "https://example.test/login",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.PollLoginHandler = async (_, _) =>
        {
            started.TrySetResult();
            await gate.Task;
            return new LoginPollResult { Status = LoginPollStatus.Succeeded, User = new BiliUser { Name = "Late" } };
        };
        var completed = 0;
        var viewModel = new LoginWindowViewModel(
            session,
            new StubDesktopWindowService(),
            _ => null,
            TimeSpan.FromHours(1));
        viewModel.Completed += _ => Interlocked.Increment(ref completed);

        await viewModel.RefreshQrCommand.ExecuteAsync(null);
        var poll = viewModel.PollOnceAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.Dispose();
        gate.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, completed);
        Assert.Equal("请使用 B 站手机客户端扫码", viewModel.StatusText);
    }

    [Fact]
    public async Task Dispose_DuringManualLogin_DoesNotRaiseCompleted()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        var userRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var userGate = new TaskCompletionSource<BiliUser?>(TaskCreationOptions.RunContinuationsAsynchronously);
        api.CurrentUserHandler = async cancellationToken =>
        {
            userRequested.TrySetResult();
            return await userGate.Task.WaitAsync(cancellationToken);
        };

        var completed = 0;
        var viewModel = new LoginWindowViewModel(session, new StubDesktopWindowService())
        {
            SessDataInput = "abc%2C123",
        };
        viewModel.Completed += _ => Interlocked.Increment(ref completed);

        var login = viewModel.ManualLoginCommand.ExecuteAsync(null);
        await userRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.Dispose();
        userGate.SetResult(new BiliUser { Name = "Late" });
        await login.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, completed);
    }
}