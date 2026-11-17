using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Comments;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Modules.Posts;
using NetPress.Modules.Webhooks;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>真实站点经持久队列向本机 HTTP 接收端投递，核对订阅、签名和重试边界。</summary>
public sealed class WebhookTests
{
    private const string SigningKey = "部署方的私密签名密钥";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 发布和删除通知随内容回滚且成功发布只产生一个任务()
    {
        const string failure = "通知入队后故意回滚";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Webhooks:Endpoint"] = "https://webhook.example.test/callback",
            ["Webhooks:SigningKey"] = SigningKey,
        }).Build();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(WebhooksPlugin)],
            configure: null, theme: null, themesPath: null, install: true, cancellationToken: Ct,
            hostServices: services => services.AddSingleton<IConfiguration>(configuration));
        await SettingsAsync(site, true);
        var draft = (await site.Content.SaveAsync(new ContentDraft("post") { Title = "等待发布" }, Ct)).Content!;
        Assert.Empty(await JobsAsync(site));

        var publish = draft.ToDraft() with { Status = ContentStatus.Published };
        await using (var scope = site.CreateScope())
        {
            var services = scope.ServiceProvider;
            var contents = services.GetRequiredService<IContentStore>();
            var db = services.GetRequiredService<NetPressDbContext>();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveBatchAsync<bool>(async token =>
            {
                Assert.NotNull((await contents.SaveAsync(publish, token)).Content);
                Assert.True(await contents.DeleteAsync(draft.Id, token));
                var jobs = await services.GetRequiredService<IJobQueue>().QueryAsync(new JobQuery { Type = "webhook.deliver" }, token);
                Assert.Equal(["content.deleted", "content.published"], jobs.Items.Select(EventName).Order(StringComparer.Ordinal));
                throw new InvalidOperationException(failure);
            }, Ct));
            Assert.Equal(failure, error.Message);
        }

        Assert.Empty(await JobsAsync(site));
        await using var read = site.CreateScope();
        Assert.Equal(draft, await read.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(draft.Id, Ct));

        var published = (await site.Content.SaveAsync(publish, Ct)).Content!;
        var publishedJob = Assert.Single(await JobsAsync(site));
        Assert.Equal("content.published", EventName(publishedJob));
        Assert.Equal(published.Id, publishedJob.Payload.GetProperty("event").GetProperty("objectId").GetInt64());

        Assert.NotNull((await site.Content.SaveAsync(published.ToDraft() with { Title = "发布后修改" }, Ct)).Content);
        Assert.Equal(publishedJob.Id, Assert.Single(await JobsAsync(site)).Id);

        Assert.True(await site.Content.DeleteAsync(published.Id, Ct));
        Assert.Equal(["content.deleted", "content.published"], (await JobsAsync(site)).Select(EventName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task 站点事件签名投递重试关闭订阅与更换接收端()
    {
        await using var receiver = await Receiver.StartAsync();
        await using var replacement = await Receiver.StartAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Webhooks:Endpoint"] = receiver.Address,
            ["Webhooks:SigningKey"] = SigningKey,
        }).Build();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(WebhooksPlugin)],
            configure: null, theme: null, themesPath: null, install: true, cancellationToken: Ct,
            hostServices: services => services.AddSingleton<IConfiguration>(configuration));
        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
        var clock = factory.Fixture.Clock;

        // 未订阅的发布、评论和删除都不排队。
        var disabled = await PublishAsync(site, "未订阅");
        await CommentAsync(site, disabled.Id);
        Assert.True(await site.Content.DeleteAsync(disabled.Id, Ct));
        Assert.Empty(await JobsAsync(site));
        Assert.Empty(receiver.Requests);

        await SettingsAsync(site, true);
        var post = await PublishAsync(site, "私密正文不进入通知");
        var comment = await CommentAsync(site, post.Id);
        var edited = await site.Services.GetRequiredService<ICommentStore>().SaveAsync(comment.ToDraft() with { Body = "修改评论" }, Ct);
        Assert.NotNull(edited.Comment);
        Assert.True(await site.Content.DeleteAsync(post.Id, Ct));
        var initial = await JobsAsync(site);
        Assert.Equal(3, initial.Count);
        Assert.All(initial, static job => Assert.Equal(5, job.MaxAttempts));
        Assert.Equal(3, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(3, receiver.Requests.Count);
        AssertEvent(receiver.Requests, "content.published", post.Id, "post", null, clock.GetUtcNow());
        AssertEvent(receiver.Requests, "content.deleted", post.Id, "post", null, clock.GetUtcNow());
        AssertEvent(receiver.Requests, "comment.created", comment.Id, "comment", post.Id, clock.GetUtcNow());
        Assert.All(await JobsAsync(site), static job => Assert.Equal(JobStatus.Succeeded, job.Status));

        // 每个开关独立生效：关闭其中一个时，另外两个事件继续投递。
        foreach (var disabledEvent in new[] { "content.published", "content.deleted", "comment.created" })
        {
            await SettingsAsync(site, disabledEvent != "content.published", disabledEvent != "content.deleted", disabledEvent != "comment.created");
            var before = receiver.Requests.Count;
            var selective = await PublishAsync(site, "单项订阅");
            await CommentAsync(site, selective.Id);
            Assert.True(await site.Content.DeleteAsync(selective.Id, Ct));
            var selected = (await JobsAsync(site)).Where(static job => job.Status == JobStatus.Pending).ToArray();
            Assert.Equal(2, selected.Length);
            Assert.DoesNotContain(selected, job => EventName(job) == disabledEvent);
            Assert.Equal(2, await runner.RunPendingAsync(cancellationToken: Ct));
            Assert.Equal(before + 2, receiver.Requests.Count);
        }

        await SettingsAsync(site, true);
        // 非成功响应保留同一任务；下一次仍使用原事件 ID、时间、字节和签名。
        receiver.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await PublishAsync(site, "重试后成功");
        var retry = Assert.Single(await JobsAsync(site), static job => job.Status == JobStatus.Pending);
        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        var first = receiver.Requests[^1];
        var pending = (await JobsAsync(site)).Single(job => job.Id == retry.Id);
        Assert.Equal(JobStatus.Failed, pending.Status);
        Assert.Equal(1, pending.Attempts);
        Assert.Equal(0, await runner.RunPendingAsync(cancellationToken: Ct));
        receiver.StatusCode = StatusCodes.Status204NoContent;
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(first.Body, receiver.Requests[^1].Body);
        Assert.Equal(first.Signature, receiver.Requests[^1].Signature);
        Assert.Equal(JobStatus.Succeeded, (await JobsAsync(site)).Single(job => job.Id == retry.Id).Status);

        // 已排队的三类通知也遵守关闭后的设置。
        var queued = await PublishAsync(site, "排队后关闭");
        await CommentAsync(site, queued.Id);
        Assert.True(await site.Content.DeleteAsync(queued.Id, Ct));
        var received = receiver.Requests.Count;
        await SettingsAsync(site, false);
        Assert.Equal(3, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(received, receiver.Requests.Count);
        var count = (await JobsAsync(site)).Count;
        disabled = await PublishAsync(site, "再次关闭");
        await CommentAsync(site, disabled.Id);
        Assert.True(await site.Content.DeleteAsync(disabled.Id, Ct));
        Assert.Equal(count, (await JobsAsync(site)).Count);

        // 部署地址改变后，旧接收端的任务不能发送到新接收端。
        await SettingsAsync(site, true);
        receiver.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await PublishAsync(site, "旧地址失败");
        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        received = receiver.Requests.Count;
        configuration["Webhooks:Endpoint"] = replacement.Address;
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        Assert.Equal(received, receiver.Requests.Count);
        Assert.Empty(replacement.Requests);
        var newPost = await PublishAsync(site, "新接收端");
        Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
        AssertEvent(replacement.Requests, "content.published", newPost.Id, "post", null, clock.GetUtcNow());

        // 持续失败只尝试登记的五次，随后进入死信状态。
        replacement.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await PublishAsync(site, "达到重试上限");
        var exhausted = Assert.Single(await JobsAsync(site), static job => job.Status == JobStatus.Pending);
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: Ct));
            var state = (await JobsAsync(site)).Single(job => job.Id == exhausted.Id);
            Assert.Equal(attempt, state.Attempts);
            Assert.Equal(attempt == 5 ? JobStatus.Dead : JobStatus.Failed, state.Status);
            clock.Advance(TimeSpan.FromHours(1));
        }

        Assert.Equal(0, await runner.RunPendingAsync(cancellationToken: Ct));
        var failures = replacement.Requests.Skip(1).ToArray();
        Assert.Equal(5, failures.Length);
        Assert.All(failures, request =>
        {
            Assert.Equal(failures[0].Body, request.Body);
            Assert.Equal(failures[0].Signature, request.Signature);
            AssertSignature(request);
        });
    }

    private static async Task<Content> PublishAsync(TestSite site, string title) =>
        (await site.Content.SaveAsync(new ContentDraft("post") { Title = title, Status = ContentStatus.Published }, Ct)).Content!;

    private static async Task<Comment> CommentAsync(TestSite site, long contentId) =>
        (await site.Services.GetRequiredService<ICommentStore>().SaveAsync(new CommentDraft(contentId)
        {
            AuthorName = "私密作者",
            AuthorEmail = "private@example.test",
            Body = "私密评论正文",
        }, Ct)).Comment!;

    private static Task SettingsAsync(TestSite site, bool enabled) => SettingsAsync(site, enabled, enabled, enabled);

    private static async Task SettingsAsync(TestSite site, bool published, bool deleted, bool comment)
    {
        using var json = JsonDocument.Parse($$"""{"published":{{published.ToString().ToLowerInvariant()}},"deleted":{{deleted.ToString().ToLowerInvariant()}},"comment":{{comment.ToString().ToLowerInvariant()}}}""");
        await site.Settings.SaveAsync("netpress.webhooks", json.RootElement, cancellationToken: Ct);
    }

    private static async Task<IReadOnlyList<Job>> JobsAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IJobQueue>().QueryAsync(new JobQuery { Type = "webhook.deliver" }, Ct)).Items;
    }

    private static string? EventName(Job job) => job.Payload.GetProperty("event").GetProperty("name").GetString();

    private static void AssertEvent(IReadOnlyList<Received> requests, string name, long id, string type, long? contentId, DateTimeOffset occurredAt)
    {
        var request = Assert.Single(requests, request =>
        {
            using var json = JsonDocument.Parse(request.Body);
            return json.RootElement.GetProperty("name").GetString() == name;
        });
        AssertSignature(request);
        using var json = JsonDocument.Parse(request.Body);
        var body = json.RootElement;
        Assert.NotEqual(Guid.Empty, body.GetProperty("deliveryId").GetGuid());
        Assert.Equal(occurredAt, body.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal(id, body.GetProperty("objectId").GetInt64());
        Assert.Equal(type, body.GetProperty("objectType").GetString());
        Assert.Equal(contentId, body.GetProperty("contentId").ValueKind == JsonValueKind.Null ? (long?)null : body.GetProperty("contentId").GetInt64());
        Assert.Equal(6, body.EnumerateObject().Count());
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal("POST", request.Method);
    }

    private static void AssertSignature(Received request) => Assert.Equal(
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(SigningKey), request.Body)), request.Signature);

    private sealed record Received(byte[] Body, string Signature, string? ContentType, string Method);

    /// <summary>以系统分配端口运行 Kestrel，保留收到的原始字节，避免模拟 HTTP 处理器掩盖传输问题。</summary>
    private sealed class Receiver(WebApplication app) : IAsyncDisposable
    {
        private readonly Lock _lock = new();
        private readonly List<Received> _requests = [];
        public string Address => app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/callback";
        public int StatusCode { get; set; } = StatusCodes.Status204NoContent;
        public IReadOnlyList<Received> Requests
        {
            get
            {
                lock (_lock)
                {
                    return [.. _requests];
                }
            }
        }

        public static async Task<Receiver> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(static options => options.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            var receiver = new Receiver(app);
            app.Run(async context =>
            {
                using var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body, context.RequestAborted);
                lock (receiver._lock)
                {
                    receiver._requests.Add(new(body.ToArray(), context.Request.Headers["X-NetPress-Signature"].ToString(), context.Request.ContentType, context.Request.Method));
                }

                context.Response.StatusCode = receiver.StatusCode;
            });
            await app.StartAsync(Ct);
            return receiver;
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }
}
