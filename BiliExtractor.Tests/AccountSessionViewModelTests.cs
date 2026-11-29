using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class AccountSessionViewModelTests
{
    [Fact]
    public async Task Initialize_RestoresCredentialAndUser()
    {
        var api = new StubBiliApiClient
        {
            CurrentUser = new BiliUser { Name = "Alice" },
        };
        var store = new InMemoryCredentialStore
        {
            Credential = new BiliCredential { SessData = "session" },
        };
        using var session = new BiliSession(api, store);
        var statuses = new List<string>();
        using var account = CreateAccount(session, statuses);

        await account.InitializeAsync();

        Assert.True(account.IsLoggedIn);
        Assert.Contains("Alice", account.LoginStatusText);
        Assert.Empty(statuses);
    }

    [Fact]
    public async Task Initialize_NoCredential_RemainsGuest()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        using var account = CreateAccount(session, new List<string>());

        await account.InitializeAsync();

        Assert.False(account.IsLoggedIn);
        Assert.Equal("游客模式", account.LoginStatusText);
    }

    [Fact]
    public async Task Login_SuccessUpdatesStateAndRefreshesQualities()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        var statuses = new List<string>();
        var refreshCount = 0;
        using var account = new AccountSessionViewModel(
            session,
            _ => Task.FromResult<LoginResult?>(new LoginResult(true, new BiliUser { Name = "Bob" })),
            () =>
            {
                refreshCount++;
                return Task.CompletedTask;
            },
            statuses.Add);

        await account.LoginCommand.ExecuteAsync(null);

        Assert.True(account.IsLoggedIn);
        Assert.Equal("已登录 · Bob", account.LoginStatusText);
        Assert.Equal(1, refreshCount);
        Assert.Equal("登录成功，画质选项已刷新。", statuses[^1]);
    }

    [Fact]
    public async Task ConcurrentLogin_SecondClickIsIgnored()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        var dialogStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogResult = new TaskCompletionSource<LoginResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var account = new AccountSessionViewModel(
            session,
            async _ =>
            {
                Interlocked.Increment(ref calls);
                dialogStarted.TrySetResult();
                return await dialogResult.Task;
            },
            () => Task.CompletedTask,
            _ => { });

        var first = account.LoginCommand.ExecuteAsync(null);
        await dialogStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = account.LoginCommand.ExecuteAsync(null);
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, calls);

        dialogResult.SetResult(new LoginResult(true, new BiliUser { Name = "Bob" }));
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(account.IsLoggedIn);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Dispose_DuringLogin_DoesNotPublishState()
    {
        var api = new StubBiliApiClient();
        var store = new InMemoryCredentialStore();
        using var session = new BiliSession(api, store);
        var dialogStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogResult = new TaskCompletionSource<LoginResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var statuses = new List<string>();
        var account = new AccountSessionViewModel(
            session,
            async _ =>
            {
                dialogStarted.TrySetResult();
                return await dialogResult.Task;
            },
            () => Task.CompletedTask,
            statuses.Add);

        var login = account.LoginCommand.ExecuteAsync(null);
        await dialogStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        account.Dispose();
        dialogResult.SetResult(new LoginResult(true, new BiliUser { Name = "Late" }));
        await login.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(account.IsLoggedIn);
        Assert.DoesNotContain(statuses, status => status.Contains("登录成功"));
    }

    [Fact]
    public async Task Logout_ClearsCredentialAndRestoresGuestState()
    {
        var api = new StubBiliApiClient
        {
            CurrentUser = new BiliUser { Name = "Alice" },
        };
        var store = new InMemoryCredentialStore
        {
            Credential = new BiliCredential { SessData = "session" },
        };
        using var session = new BiliSession(api, store);
        var statuses = new List<string>();
        var refreshCount = 0;
        using var account = new AccountSessionViewModel(
            session,
            _ => Task.FromResult<LoginResult?>(null),
            () =>
            {
                refreshCount++;
                return Task.CompletedTask;
            },
            statuses.Add);

        await account.InitializeAsync();
        await account.LogoutCommand.ExecuteAsync(null);

        Assert.False(account.IsLoggedIn);
        Assert.Equal("游客模式", account.LoginStatusText);
        Assert.Null(store.Credential);
        Assert.Equal(1, refreshCount);
        Assert.Equal("已退出登录。", statuses[^1]);
    }

    [Fact]
    public async Task Logout_DeleteFailure_ReportsWarningAndGuestState()
    {
        var api = new StubBiliApiClient
        {
            CurrentUser = new BiliUser { Name = "Alice" },
        };
        var store = new InMemoryCredentialStore
        {
            Credential = new BiliCredential { SessData = "session" },
            DeleteException = new BiliException(BiliErrorKind.Storage, "本地凭据删除失败"),
        };
        using var session = new BiliSession(api, store);
        var statuses = new List<string>();
        using var account = new AccountSessionViewModel(
            session,
            _ => Task.FromResult<LoginResult?>(null),
            () => Task.CompletedTask,
            statuses.Add);

        await account.InitializeAsync();
        await account.LogoutCommand.ExecuteAsync(null);

        Assert.False(account.IsLoggedIn);
        Assert.Equal("游客模式", account.LoginStatusText);
        Assert.Contains(statuses, status => status.Contains("本地凭据删除失败"));
        Assert.Contains("本地凭据可能仍存在", statuses[^1]);
    }

    private static AccountSessionViewModel CreateAccount(BiliSession session, List<string> statuses)
        => new(
            session,
            _ => Task.FromResult<LoginResult?>(null),
            () => Task.CompletedTask,
            statuses.Add);
}