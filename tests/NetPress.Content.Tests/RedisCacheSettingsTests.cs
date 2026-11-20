using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Plugins.RedisCache;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>Redis 独立安装时的后台权限、凭据保护与禁用状态。</summary>
public sealed class RedisCacheSettingsTests
{
    private const string Api = "/api/netpress.redis-cache/v1";
    private const string Settings = Api + "/settings";
    private const string SettingsKey = "netpress.redis-cache.connection";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员独立配置Redis_凭据不泄露且关闭时不连接()
    {
        // 两个本机监听器仅用于观察意外连接，不运行 Redis。
        using var originalEndpoint = new TcpListener(IPAddress.Loopback, 0);
        using var replacementEndpoint = new TcpListener(IPAddress.Loopback, 0);
        originalEndpoint.Start();
        replacementEndpoint.Start();
        const string password = "redis-test-password";
        var edit = new
        {
            host = "127.0.0.1",
            port = ((IPEndPoint)originalEndpoint.LocalEndpoint).Port,
            username = "cache-user",
            password = (string?)password,
            tls = false,
            enabled = false,
            clearPassword = false,
        };

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(RedisCachePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "PUT", Settings, edit, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Settings, edit, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Settings, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", Api + "/test", edit, users.Editor, cancellationToken: Ct)).StatusCode);

        var defaults = ReadView(await ApiClient.GetAsync(site, Settings, users.Admin, cancellationToken: Ct));
        Assert.Equal("", defaults.GetProperty("host").GetString());
        Assert.Equal(6379, defaults.GetProperty("port").GetInt32());
        Assert.False(defaults.GetProperty("enabled").GetBoolean());
        Assert.False(defaults.GetProperty("hasPassword").GetBoolean());
        Assert.Null(await ReadStoredAsync());
        await AssertInactiveAsync();

        var saved = await ApiClient.SendAsync(site, "PUT", Settings, edit, users.Admin, cancellationToken: Ct);
        Assert.True(ReadView(saved).GetProperty("hasPassword").GetBoolean());
        var stored = Assert.IsType<JsonElement>(await ReadStoredAsync());
        var encrypted = Assert.IsType<string>(stored.GetProperty("protectedPassword").GetString());
        Assert.DoesNotContain(password, stored.GetRawText(), StringComparison.Ordinal);
        var protection = site.Services.GetRequiredService<IDataProtectionProvider>();
        Assert.Equal(password, protection.CreateProtector(SettingsKey + ".password.v1").Unprotect(encrypted));
        Assert.DoesNotContain(encrypted, saved.Body, StringComparison.Ordinal);

        var read = await ApiClient.GetAsync(site, Settings, users.Admin, cancellationToken: Ct);
        Assert.True(ReadView(read).GetProperty("hasPassword").GetBoolean());
        Assert.DoesNotContain(encrypted, read.Body, StringComparison.Ordinal);
        Assert.True(ReadView(await ApiClient.SendAsync(site, "PUT", Settings, edit with { password = "" }, users.Admin,
            cancellationToken: Ct)).GetProperty("hasPassword").GetBoolean());
        Assert.Equal(encrypted, Assert.IsType<JsonElement>(await ReadStoredAsync()).GetProperty("protectedPassword").GetString());

        // 修改端点时，保存与探测都拒绝把已有密码带到另一个端口。
        var replacement = edit with { port = ((IPEndPoint)replacementEndpoint.LocalEndpoint).Port, password = null };
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Settings, replacement, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", Api + "/test", replacement, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(edit.port, Assert.IsType<JsonElement>(await ReadStoredAsync()).GetProperty("port").GetInt32());
        Assert.False(replacementEndpoint.Pending());

        var cleared = ReadView(await ApiClient.SendAsync(site, "PUT", Settings, replacement with { clearPassword = true }, users.Admin, cancellationToken: Ct));
        Assert.Equal(replacement.port, cleared.GetProperty("port").GetInt32());
        Assert.False(cleared.GetProperty("hasPassword").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Assert.IsType<JsonElement>(await ReadStoredAsync()).GetProperty("protectedPassword").ValueKind);
        await AssertInactiveAsync();
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", Settings, user: users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Null(await ReadStoredAsync());
        Assert.False(originalEndpoint.Pending());
        Assert.False(replacementEndpoint.Pending());

        JsonElement ReadView(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.Equal("private, no-store", response.Headers.CacheControl.ToString());
            var view = ApiClient.Json(response);
            Assert.False(view.TryGetProperty("password", out _));
            Assert.False(view.TryGetProperty("protectedPassword", out _));
            Assert.DoesNotContain(password, response.Body, StringComparison.Ordinal);
            return view;
        }

        async Task<JsonElement?> ReadStoredAsync()
        {
            await using var scope = site.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync(SettingsKey, Ct);
        }

        async Task AssertInactiveAsync()
        {
            await using var scope = site.CreateScope();
            var services = scope.ServiceProvider;
            Assert.False(services.GetRequiredService<IGroupedObjectCache>().SharedEnabled);
            Assert.False(Assert.Single(services.GetServices<CacheStoreRegistration<IOutputCacheStore>>(), static store => store.Name == "redis").IsConfigured);
            var objects = services.GetRequiredKeyedService<IDistributedCache>("core.redis");
            var output = services.GetRequiredKeyedService<IOutputCacheStore>("redis");
            await Assert.ThrowsAsync<IOException>(() => objects.GetAsync("disabled", Ct));
            await Assert.ThrowsAsync<IOException>(() => output.GetAsync("disabled", Ct).AsTask());
        }
    }
}
