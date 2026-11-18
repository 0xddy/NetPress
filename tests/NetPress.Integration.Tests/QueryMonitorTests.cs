using System.Data.Common;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Plugins;
using NetPress.Plugins.QueryMonitor;
using NetPress.Rendering;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Integration.Tests;

/// <summary>同一站点的前台和 API 请求采集、权限、记录归属与插件停用。</summary>
public sealed class QueryMonitorTests
{
    private const string Requests = "/api/netpress.query-monitor/v1/requests";
    private const string RequestId = "X-QM-Request-Id";
    private const string Marker = "data-query-monitor=";
    private const string Article = "/query-monitor-fixture";
    private const string ProbeId = "test.query-monitor-probe";
    private const string PrivateLiteral = "qm-private-sql-value";

    [Fact]
    public async Task 实际请求可由本人查看诊断且匿名和其他用户无法读取()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var themes = Directory.CreateTempSubdirectory("netpress-query-monitor-");
        try
        {
            var directory = Path.Combine(themes.FullName, "fixture");
            Directory.CreateDirectory(Path.Combine(directory, "layouts"));
            Directory.CreateDirectory(Path.Combine(directory, "templates"));
            await File.WriteAllTextAsync(Path.Combine(directory, "theme.json"),
                """{"id":"fixture","name":"Query Monitor fixture","version":"1.0.0"}""", cancellation);
            await File.WriteAllTextAsync(Path.Combine(directory, "layouts", "base.liquid"),
                "<!doctype html><html><head>{% head %}</head><body>{% renderbody %}{% footer %}</body></html>", cancellation);
            await File.WriteAllTextAsync(Path.Combine(directory, "templates", "single.liquid"),
                "{% layout 'base' %}\n<article>{{ content.title }}</article>", cancellation);

            TypePluginSource.Entry posts = typeof(PostsPlugin);
            TypePluginSource.Entry probe = new(typeof(SqlProbePlugin), new PluginManifest
            {
                Id = ProbeId,
                Name = "Query Monitor SQL probe",
                Version = "1.0.0",
                Assembly = typeof(SqlProbePlugin).Assembly.GetName().Name + ".dll",
            });
            await using var fixture = new ShellFixture();
            await using var site = await fixture.CreateSiteAsync(
                new TestSiteOptions { ThemesPath = themes.FullName, Theme = "fixture" },
                [posts, probe, typeof(QueryMonitorPlugin)], cancellationToken: cancellation);
            var saved = await site.Content.SaveAsync(new ContentDraft("post")
            {
                Slug = "query-monitor-fixture",
                Title = "Query Monitor fixture article",
                Body = BlockTree.FromText("诊断夹具正文"),
                Status = ContentStatus.Published,
            }, cancellation);
            var post = Assert.IsType<Content>(saved.Content);

            var completed = Channel.CreateUnbounded<bool>();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(site.HostServices.GetRequiredService<IHttpContextAccessor>());
            builder.Services.AddSingleton(site.ShellHost);
            await using var app = builder.Build();
            app.Use((http, next) =>
            {
                // Kestrel 按注册顺序的逆序执行完成回调，等插件存档之后才检查记录。
                http.Response.OnCompleted(() =>
                {
                    completed.Writer.TryWrite(true);
                    return Task.CompletedTask;
                });
                return next(http);
            });
            app.UseNetPressShell();
            await app.StartAsync(cancellation);
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls)),
            };

            var owner = await LoginAsync("monitor-owner", CoreRoles.Administrator);
            var other = await LoginAsync("monitor-other", CoreRoles.Administrator);
            var subscriber = await LoginAsync("monitor-subscriber", CoreRoles.Subscriber);

            var anonymous = await GetAsync(Article, StatusCodes.Status200OK);
            Assert.False(anonymous.Headers.ContainsKey(RequestId));
            Assert.DoesNotContain(Marker, anonymous.Body, StringComparison.Ordinal);

            var publicPage = await GetAsync(Article, StatusCodes.Status200OK, owner);
            var frontId = publicPage.Headers[RequestId].ToString();
            Assert.False(string.IsNullOrWhiteSpace(frontId));
            Assert.Contains(Marker, publicPage.Body, StringComparison.Ordinal);
            Assert.Contains(frontId, publicPage.Body, StringComparison.Ordinal);

            var front = await GetAsync($"{Requests}/{frontId}", StatusCodes.Status200OK, owner);
            var events = ReadJson(front).GetProperty("events").EnumerateArray().ToArray();
            Assert.Contains(events, item => IsCategory(item, "template"));
            Assert.Contains(events, item => IsCategory(item, "hook") && item.GetProperty("component").GetString() == ProbeId);
            var probes = events.Where(item => IsCategory(item, "sql") && item.GetProperty("component").GetString() == ProbeId).ToArray();
            var reads = probes.Where(item => !item.GetProperty("failed").GetBoolean()).ToArray();
            Assert.Equal(2, reads.Length);
            Assert.Equal("SELECT", reads[0].GetProperty("label").GetString());
            Assert.Contains("?", reads[0].GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(reads[0].GetProperty("sqlKey").GetString()));
            Assert.Equal(reads[0].GetProperty("sqlKey").GetString(), reads[1].GetProperty("sqlKey").GetString());
            Assert.Single(probes, item => item.GetProperty("failed").GetBoolean());
            Assert.Contains(events, item => IsCategory(item, "log") && item.GetProperty("label").GetString() == "probe-work");
            Assert.DoesNotContain(PrivateLiteral, front.Body, StringComparison.Ordinal);

            var contentApi = $"/api/v1/content/post/{post.Id}?include=false";
            var api = await GetAsync(contentApi, StatusCodes.Status200OK, owner);
            var apiId = api.Headers[RequestId].ToString();
            Assert.False(string.IsNullOrWhiteSpace(apiId));
            Assert.NotEqual(frontId, apiId);
            var apiDetail = await GetAsync($"{Requests}/{apiId}", StatusCodes.Status200OK, owner);
            Assert.Equal(apiId, ReadJson(apiDetail).GetProperty("id").GetString());

            var history = ReadJson(await GetAsync(Requests, StatusCodes.Status200OK, owner));
            Assert.Contains(history.EnumerateArray(), item => item.GetProperty("id").GetString() == frontId);
            Assert.Contains(history.EnumerateArray(), item => item.GetProperty("id").GetString() == apiId);
            await GetAsync($"{Requests}/{frontId}", StatusCodes.Status401Unauthorized);
            await GetAsync(Requests, StatusCodes.Status403Forbidden, subscriber);
            await GetAsync($"{Requests}/{frontId}", StatusCodes.Status404NotFound, other);
            var otherHistory = ReadJson(await GetAsync(Requests, StatusCodes.Status200OK, other));
            Assert.DoesNotContain(otherHistory.EnumerateArray(), item => item.GetProperty("id").GetString() == frontId);

            var denied = await GetAsync(Article, StatusCodes.Status200OK, subscriber);
            Assert.False(denied.Headers.ContainsKey(RequestId));
            Assert.DoesNotContain(Marker, denied.Body, StringComparison.Ordinal);

            var reload = await site.ReloadAsync([posts, probe], cancellation);
            Assert.True(reload.Succeeded, reload.Error?.ToString());
            var disabled = await GetAsync(Article, StatusCodes.Status200OK, owner);
            Assert.False(disabled.Headers.ContainsKey(RequestId));
            Assert.DoesNotContain(Marker, disabled.Body, StringComparison.Ordinal);
            await GetAsync(Requests, StatusCodes.Status404NotFound, owner);

            async Task<string> LoginAsync(string userName, string role)
            {
                const string password = "secret-pass-1";
                var user = await site.Users.SaveAsync(new UserDraft
                {
                    UserName = userName,
                    Email = userName + "@example.test",
                    Roles = [role],
                }, password, cancellation);
                Assert.False(user.Vetoed, string.Join("；", user.Messages));
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/account/login")
                {
                    Content = JsonContent.Create(new { userName, password }),
                };
                var login = await SendAsync(request, StatusCodes.Status200OK);
                return Assert.Single(login.Headers.SetCookie.Select(static header => header!.Split(';')[0]),
                    static pair => pair.StartsWith("np_auth=", StringComparison.Ordinal));
            }

            async Task<TestResponse> GetAsync(string path, int status, string? cookie = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                if (cookie is not null)
                {
                    request.Headers.Add("Cookie", cookie);
                }

                return await SendAsync(request, status);
            }

            async Task<TestResponse> SendAsync(HttpRequestMessage request, int status)
            {
                using var response = await client.SendAsync(request, cancellation);
                var body = await response.Content.ReadAsStringAsync(cancellation);
                Assert.True((int)response.StatusCode == status, $"{request.Method} {request.RequestUri}: {response.StatusCode}, {body}");
                using var completion = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                completion.CancelAfter(TimeSpan.FromSeconds(10));
                await completed.Reader.ReadAsync(completion.Token);
                var headers = new HeaderDictionary();
                foreach (var (name, values) in response.Headers)
                {
                    headers[name] = values.ToArray();
                }

                return new TestResponse((int)response.StatusCode, body, headers);
            }
        }
        finally
        {
            themes.Delete(recursive: true);
        }
    }

    private static JsonElement ReadJson(TestResponse response)
    {
        using var document = JsonDocument.Parse(response.Body);
        return document.RootElement.Clone();
    }

    private static bool IsCategory(JsonElement item, string category) => item.GetProperty("category").GetString() == category;

    /// <summary>在实际前台渲染钩子里发出一条可归因并可检查脱敏的 SQL。</summary>
    public sealed class SqlProbePlugin : Plugin
    {
        public override void Configure(IShellBuilder shell) =>
            shell.Hooks.FilterAsync(RenderHooks.Head, static async (html, _, hook) =>
            {
                var db = hook.Services.GetRequiredService<NetPressDbContext>();
                using var source = new ActivitySource("NetPress.QueryMonitor");
                using var work = source.StartActivity("probe-work");
                const string read = "SELECT '" + PrivateLiteral + "';";
                await db.Database.ExecuteSqlRawAsync(read, hook.CancellationToken);
                await db.Database.ExecuteSqlRawAsync(read, hook.CancellationToken);
                try
                {
                    await db.Database.ExecuteSqlRawAsync("SELECT * FROM qm_fixture_missing_table", hook.CancellationToken);
                }
                catch (DbException)
                {
                    // 这条预期的查询错误供面板归因；页面仍应成功渲染。
                }
                return html;
            }, id: "select-fixture");
    }
}
