using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class LoginWindowViewModelTests
{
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