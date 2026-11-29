using System.Text;
using System.Text.Json;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Security;
using BiliExtractor.Core.Services;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class CredentialTests
{
    [Fact]
    public void Parse_PlainSessData_IsAccepted()
    {
        var credential = BiliCredentialParser.Parse("abc%2C123");

        Assert.Equal("abc%2C123", credential.SessData);
        Assert.True(credential.HasSession);
    }

    [Fact]
    public void Parse_CookieString_ExtractsAllKnownFields()
    {
        var credential = BiliCredentialParser.Parse(
            "SESSDATA=abc%2C123; bili_jct=J; DedeUserID=42; DedeUserID__ckMd5=M");

        Assert.Equal("abc%2C123", credential.SessData);
        Assert.Equal("J", credential.BiliJct);
        Assert.Equal("42", credential.DedeUserId);
        Assert.Equal("M", credential.DedeUserIdChecksum);
        Assert.Equal(42, credential.Mid);
    }

    [Fact]
    public void Parse_RedirectUrl_KeepsCookieEncoding()
    {
        var credential = BiliCredentialParser.Parse(
            "https://passport.biligame.com/crossDomain?SESSDATA=abc%2C123&bili_jct=J&DedeUserID=42");

        Assert.Equal("abc%2C123", credential.SessData);
        Assert.Equal("J", credential.BiliJct);
        Assert.Equal(42, credential.Mid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_Empty_ThrowsCredentialError(string raw)
    {
        var exception = Assert.Throws<BiliException>(() => BiliCredentialParser.Parse(raw));

        Assert.Equal(BiliErrorKind.Credential, exception.Kind);
    }

    [Fact]
    public void FromLoginResponse_PrefersSetCookieHeaders()
    {
        var credential = BiliCredentialParser.FromLoginResponse(
            new[] { "SESSDATA=header%2Cvalue; Path=/; Domain=.bilibili.com", "bili_jct=HJ" },
            "https://passport.biligame.com/crossDomain?SESSDATA=urlValue&bili_jct=UJ");

        Assert.NotNull(credential);
        Assert.Equal("header%2Cvalue", credential!.SessData);
        Assert.Equal("HJ", credential.BiliJct);
    }

    [Fact]
    public void FromLoginResponse_FallsBackToRedirectUrl()
    {
        var credential = BiliCredentialParser.FromLoginResponse(
            Array.Empty<string>(),
            "https://passport.biligame.com/crossDomain?SESSDATA=urlValue&bili_jct=UJ");

        Assert.NotNull(credential);
        Assert.Equal("urlValue", credential!.SessData);
        Assert.Equal("UJ", credential.BiliJct);
    }

    [Fact]
    public void FromLoginResponse_WithoutSessData_ReturnsNull()
    {
        var credential = BiliCredentialParser.FromLoginResponse(new[] { "bili_jct=J" }, null);

        Assert.Null(credential);
    }

    [Fact]
    public void Protector_RoundTripsPayload()
    {
        var key = CredentialProtector.GenerateKey();
        var plain = Encoding.UTF8.GetBytes("""{"SESSDATA":"secret"}""");

        var encrypted = CredentialProtector.Encrypt(plain, key);
        var decrypted = CredentialProtector.Decrypt(encrypted, key);

        Assert.Equal(plain, decrypted);
        Assert.NotEqual(plain, encrypted);
    }

    [Fact]
    public void Protector_TamperedPayload_Fails()
    {
        var key = CredentialProtector.GenerateKey();
        var encrypted = CredentialProtector.Encrypt(Encoding.UTF8.GetBytes("secret"), key);
        encrypted[^1] ^= 0xFF;

        var exception = Assert.Throws<BiliException>(() => CredentialProtector.Decrypt(encrypted, key));

        Assert.Equal(BiliErrorKind.Credential, exception.Kind);
    }

    [Fact]
    public void Protector_WrongKey_Fails()
    {
        var encrypted = CredentialProtector.Encrypt(
            Encoding.UTF8.GetBytes("secret"),
            CredentialProtector.GenerateKey());

        Assert.Throws<BiliException>(() => CredentialProtector.Decrypt(encrypted, CredentialProtector.GenerateKey()));
    }

    [Fact]
    public void Protector_RejectsInvalidKeyLength()
    {
        Assert.Throws<ArgumentException>(
            () => CredentialProtector.Encrypt(Encoding.UTF8.GetBytes("x"), new byte[16]));
    }

    [Fact]
    public async Task AesFileBackend_SaveLoadDelete()
    {
        var directory = NewTempDirectory();
        try
        {
            var backend = new AesFileCredentialBackend(directory);
            var payload = Encoding.UTF8.GetBytes("payload");

            await backend.SaveAsync(payload);
            var loaded = await backend.LoadAsync();

            Assert.Equal(payload, loaded);
            Assert.True(File.Exists(Path.Combine(directory, "credential.aes")));
            Assert.True(File.Exists(Path.Combine(directory, "key.bin")));
            Assert.Equal(32, new FileInfo(Path.Combine(directory, "key.bin")).Length);

            await backend.DeleteAsync();
            Assert.False(File.Exists(Path.Combine(directory, "credential.aes")));
            Assert.False(File.Exists(Path.Combine(directory, "key.bin")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AesFileBackend_TamperedFile_Fails()
    {
        var directory = NewTempDirectory();
        try
        {
            var backend = new AesFileCredentialBackend(directory);
            await backend.SaveAsync(Encoding.UTF8.GetBytes("payload"));

            var path = Path.Combine(directory, "credential.aes");
            var bytes = await File.ReadAllBytesAsync(path);
            bytes[^1] ^= 0xFF;
            await File.WriteAllBytesAsync(path, bytes);

            var exception = await Assert.ThrowsAsync<BiliException>(() => backend.LoadAsync());
            Assert.Equal(BiliErrorKind.Credential, exception.Kind);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Store_RoundTripsThroughFallbackBackend()
    {
        var directory = NewTempDirectory();
        try
        {
            var store = new SecureCredentialStore(new ICredentialBackend[]
            {
                new ThrowingCredentialBackend(),
                new AesFileCredentialBackend(directory),
            });

            await store.SaveAsync(new BiliCredential { SessData = "sess", BiliJct = "jct", Mid = 7 });

            Assert.Equal("AES-256-GCM（本地文件）", store.ActiveBackend);

            var reloaded = await new SecureCredentialStore(new ICredentialBackend[]
            {
                new ThrowingCredentialBackend(),
                new AesFileCredentialBackend(directory),
            }).LoadAsync();

            Assert.NotNull(reloaded);
            Assert.Equal("sess", reloaded!.SessData);
            Assert.Equal("jct", reloaded.BiliJct);
            Assert.Equal(7, reloaded.Mid);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Store_LoadReportsBackendFailure()
    {
        var directory = NewTempDirectory();
        try
        {
            await new AesFileCredentialBackend(directory).SaveAsync(Encoding.UTF8.GetBytes("{}"));

            var store = new SecureCredentialStore(new ICredentialBackend[]
            {
                new ThrowingCredentialBackend(),
                new AesFileCredentialBackend(directory),
            });

            var credential = await store.LoadAsync();

            Assert.Null(credential);
            Assert.NotNull(store.LastError);
            Assert.Contains("读取失败", store.LastError);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Store_RejectsEmptySessData()
    {
        var store = new SecureCredentialStore(Array.Empty<ICredentialBackend>());

        var exception = await Assert.ThrowsAsync<BiliException>(
            () => store.SaveAsync(new BiliCredential { SessData = "" }));

        Assert.Equal(BiliErrorKind.Credential, exception.Kind);
    }

    [Fact]
    public async Task Store_LoadsNewestCredentialAcrossBackends()
    {
        var older = new MemoryBackend("旧后端");
        var newer = new MemoryBackend("新后端");
        var t0 = DateTimeOffset.UtcNow.AddHours(-1);

        await older.SaveAsync(JsonSerializer.SerializeToUtf8Bytes(new BiliCredential
        {
            SessData = "old-session",
            SavedAt = t0,
        }));
        await newer.SaveAsync(JsonSerializer.SerializeToUtf8Bytes(new BiliCredential
        {
            SessData = "new-session",
            SavedAt = t0.AddMinutes(30),
        }));

        var store = new SecureCredentialStore(new ICredentialBackend[] { older, newer });
        var loaded = await store.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal("new-session", loaded!.SessData);
        Assert.Equal("新后端", store.ActiveBackend);
    }

    [Fact]
    public async Task DpapiBackend_UpdatesAndDeletesCredential()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = NewTempDirectory();
        try
        {
            var backend = new DpapiCredentialBackend(directory);
            var first = Encoding.UTF8.GetBytes("first");
            var second = Encoding.UTF8.GetBytes("second");

            await backend.SaveAsync(first);
            await backend.SaveAsync(second);
            Assert.Equal(second, await backend.LoadAsync());

            await backend.DeleteAsync();
            Assert.Null(await backend.LoadAsync());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DpapiBackend_RoundTripsOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = NewTempDirectory();
        try
        {
            var backend = new DpapiCredentialBackend(directory);
            var payload = Encoding.UTF8.GetBytes("dpapi-payload");

            await backend.SaveAsync(payload);
            Assert.Equal(payload, await backend.LoadAsync());

            await backend.DeleteAsync();
            Assert.Null(await backend.LoadAsync());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Session_SetSessData_PersistsAndLogoutClears()
    {
        var store = new MemoryCredentialStore();
        using var session = new BiliSession(new BiliApiClient(new FakeBiliTransport()), store);

        await session.SetSessDataAsync("SESSDATA=abc%2C123; bili_jct=J");

        Assert.True(session.IsLoggedIn);
        Assert.NotNull(store.Credential);
        Assert.Equal("abc%2C123", store.Credential!.SessData);

        await session.LogoutAsync();

        Assert.False(session.IsLoggedIn);
        Assert.Null(store.Credential);
    }

    [Fact]
    public async Task Session_Restore_LoadsStoredCredential()
    {
        var store = new MemoryCredentialStore
        {
            Credential = new BiliCredential { SessData = "restored" },
        };
        using var session = new BiliSession(new BiliApiClient(new FakeBiliTransport()), store);

        Assert.True(await session.RestoreAsync());
        Assert.True(session.IsLoggedIn);
        Assert.Equal("restored", session.Credential!.SessData);
    }

    [Fact]
    public async Task SecureCredentialStore_DeleteFailure_ReportsAndThrows()
    {
        var store = new SecureCredentialStore(new ICredentialBackend[]
        {
            new FailingDeleteBackend("失败后端"),
        });

        var exception = await Assert.ThrowsAsync<BiliException>(() => store.DeleteAsync());

        Assert.Equal(BiliErrorKind.Storage, exception.Kind);
        Assert.NotNull(store.LastError);
        Assert.Contains("删除失败", store.LastError);
    }

    [Fact]
    public async Task Session_Logout_DeleteFailure_ClearsMemoryAndThrows()
    {
        var store = new FailingDeleteCredentialStore
        {
            Credential = new BiliCredential { SessData = "session" },
        };
        using var session = new BiliSession(new BiliApiClient(new FakeBiliTransport()), store);

        Assert.True(await session.RestoreAsync());
        Assert.True(session.IsLoggedIn);

        await Assert.ThrowsAsync<BiliException>(() => session.LogoutAsync());

        Assert.False(session.IsLoggedIn);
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

    private sealed class MemoryCredentialStore : ICredentialStore
    {
        public BiliCredential? Credential { get; set; }

        public string? ActiveBackend => "内存";

        public string? LastError => null;

        public Task<BiliCredential?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Credential);

        public Task SaveAsync(BiliCredential credential, CancellationToken cancellationToken = default)
        {
            Credential = credential;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken cancellationToken = default)
        {
            Credential = null;
            return Task.CompletedTask;
        }
    }

    private sealed class FailingDeleteBackend : ICredentialBackend
    {
        public FailingDeleteBackend(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public bool IsAvailable => true;

        public Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<byte[]?>(null);

        public Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task DeleteAsync(CancellationToken cancellationToken = default)
            => Task.FromException(new IOException("删除失败"));
    }

    private sealed class FailingDeleteCredentialStore : ICredentialStore
    {
        public BiliCredential? Credential { get; set; }

        public string? ActiveBackend => "失败存储";

        public string? LastError => null;

        public Task<BiliCredential?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Credential);

        public Task SaveAsync(BiliCredential credential, CancellationToken cancellationToken = default)
        {
            Credential = credential;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken cancellationToken = default)
            => Task.FromException(new BiliException(BiliErrorKind.Storage, "无法删除凭据"));
    }

    private sealed class MemoryBackend : ICredentialBackend
    {
        private byte[]? _payload;

        public MemoryBackend(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public bool IsAvailable => true;

        public Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_payload);

        public Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default)
        {
            _payload = payload;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken cancellationToken = default)
        {
            _payload = null;
            return Task.CompletedTask;
        }
    }
}