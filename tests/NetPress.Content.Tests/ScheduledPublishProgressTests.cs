using Microsoft.Extensions.DependencyInjection;
using NetPress.Jobs;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>用真实站点验证定时发布跨过被否决的整批内容，并在下一次任务中重试。</summary>
public sealed class ScheduledPublishProgressTests
{
    [Fact]
    public async Task 首批到期内容全部被否决时继续发布同一时刻的后续内容()
    {
        const int batchSize = 100;
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PublishVetoPlugin)], cancellationToken: ct);
        var clock = factory.Fixture.Clock;
        var probe = site.Shell.Services.GetRequiredService<PublishProbe>();
        var dueAt = clock.GetUtcNow().AddMinutes(1);
        var dueIds = new long[batchSize + 1];
        long futureId;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            for (var i = 0; i < dueIds.Length; i++)
            {
                dueIds[i] = await ScheduleAsync($"定时发布 {i + 1}", dueAt);
            }

            futureId = await ScheduleAsync("尚未到期", dueAt.AddMinutes(1));

            async Task<long> ScheduleAsync(string title, DateTimeOffset publishedAt)
            {
                var saved = await contents.SaveAsync(new ContentDraft("post")
                {
                    Title = title,
                    Status = ContentStatus.Scheduled,
                    PublishedAt = publishedAt,
                }, ct);
                Assert.NotNull(saved.Content);
                Assert.Equal(ContentStatus.Scheduled, saved.Content.Status);
                Assert.Equal(publishedAt, saved.Content.PublishedAt);
                return saved.Content.Id;
            }
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        var firstBatch = dueIds[..batchSize];
        probe.VetoIds.UnionWith(firstBatch);
        await RunScheduledPublishAsync();
        Assert.Equal(dueIds, probe.Attempts);
        await AssertStatusesAsync(ContentStatus.Scheduled);

        probe.VetoIds.Clear();
        await RunScheduledPublishAsync();
        Assert.Equal(firstBatch, probe.Attempts);
        await AssertStatusesAsync(ContentStatus.Published);

        async Task RunScheduledPublishAsync()
        {
            await using var scope = site.CreateScope();
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var job = await queue.EnqueueAsync(CoreJobs.PublishScheduled, cancellationToken: ct);
            var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30), TimeProvider.System);
            using var run = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            probe.Attempts.Clear();
            probe.RunCancellation = run;
            try
            {
                Assert.Equal(1, await runner.RunPendingAsync(cancellationToken: run.Token));
                var completed = await queue.GetAsync(job.Id, ct);
                Assert.NotNull(completed);
                Assert.Equal(JobStatus.Succeeded, completed.Status);
            }
            finally
            {
                probe.RunCancellation = null;
            }
        }

        async Task AssertStatusesAsync(string firstBatchStatus)
        {
            await using var scope = site.CreateScope();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var page = await contents.QueryAsync(new ContentQuery
            {
                Ids = [.. dueIds, futureId],
                Statuses = [ContentStatus.Scheduled, ContentStatus.Published],
                PageSize = ContentQuery.MaxPageSize,
                NoCache = true,
            }, ct);
            var statuses = page.Items.ToDictionary(static content => content.Id, static content => content.Status);
            Assert.All(firstBatch, id => Assert.Equal(firstBatchStatus, statuses[id]));
            Assert.Equal(ContentStatus.Published, statuses[dueIds[^1]]);
            Assert.Equal(ContentStatus.Scheduled, statuses[futureId]);
        }
    }

    /// <summary>记录定时发布尝试，并可按内容 ID 否决。</summary>
    public sealed class PublishVetoPlugin : Plugin
    {
        /// <inheritdoc />
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddSingleton(new PublishProbe());

        /// <inheritdoc />
        public override void Configure(IShellBuilder shell) =>
            shell.Hooks.On(ContentHooks.Saving.For("post"), static (e, ctx) =>
            {
                if (e is { Before: { Status: ContentStatus.Scheduled } before, Draft.Status: ContentStatus.Published })
                {
                    var probe = ctx.Services.GetRequiredService<PublishProbe>();
                    // 回归时重复处理会立即取消本轮，不必等到超时。
                    if (probe.Attempts.Contains(before.Id))
                    {
                        probe.RunCancellation?.Cancel();
                    }

                    probe.Attempts.Add(before.Id);
                    if (probe.VetoIds.Contains(before.Id))
                    {
                        e.Veto("本轮暂缓发布");
                    }
                }

                return ValueTask.CompletedTask;
            }, id: "scheduled-publish-veto");
    }

    private sealed class PublishProbe
    {
        public List<long> Attempts { get; } = [];

        public HashSet<long> VetoIds { get; } = [];

        public CancellationTokenSource? RunCancellation { get; set; }
    }
}
