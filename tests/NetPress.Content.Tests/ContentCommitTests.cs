using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>验证内容、术语计数和队列任务一同提交或回滚，以及提交后的内容通知。</summary>
public sealed class ContentCommitTests
{
    private const string JobType = "tests.content-commit";
    private const string FailureMessage = "提交参与者入队后故意失败";

    [Fact]
    public async Task 内容术语和任务共同提交回滚并支持原作用域重试()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin), typeof(CommitProbePlugin)], cancellationToken: ct);
        var originalTerm = (await site.Terms.SaveAsync(new TermDraft("category") { Name = "原分类" }, ct)).Term!;
        var updatedTerm = (await site.Terms.SaveAsync(new TermDraft("category") { Name = "新分类" }, ct)).Term!;
        var draft = new ContentDraft("post")
        {
            Title = "原标题",
            Slug = "atomic-content",
            Status = ContentStatus.Published,
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [originalTerm.Id] },
        };
        factory.Recorder.Clear();

        var probe = site.Shell.Services.GetRequiredService<CommitProbe>();
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();

        probe.Fail = true;
        await AssertInjectedFailureAsync(() => contents.SaveAsync(draft, ct));
        Assert.Empty(factory.Recorder.Events);
        await AssertStateAsync(null, 0, 0);

        probe.Fail = false;
        var original = (await contents.SaveAsync(draft, ct)).Content!;
        Assert.Equal(["saved:post/atomic-content:new", "status:->published", "published:atomic-content"], factory.Recorder.Events);
        var firstJob = $"save:{original.Id}:{original.Version}";
        await AssertStateAsync(original, 1, 0, firstJob);

        factory.Recorder.Clear();
        var update = original.ToDraft() with
        {
            Title = "更新标题",
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [updatedTerm.Id] },
        };
        probe.Fail = true;
        await AssertInjectedFailureAsync(() => contents.SaveAsync(update, ct));
        Assert.Empty(factory.Recorder.Events);
        await AssertStateAsync(original, 1, 0, firstJob);
        Assert.Equal(original, await contents.GetAsync(original.Id, ct));

        probe.Fail = false;
        var updated = (await contents.SaveAsync(update, ct)).Content!;
        Assert.Equal(update.Title, updated.Title);
        Assert.Equal(original.Version + 1, updated.Version);
        Assert.Equal(["saved:post/atomic-content:update"], factory.Recorder.Events);
        var secondJob = $"save:{updated.Id}:{updated.Version}";
        await AssertStateAsync(updated, 0, 1, firstJob, secondJob);

        factory.Recorder.Clear();
        probe.Fail = true;
        await AssertInjectedFailureAsync(() => contents.DeleteAsync(updated.Id, ct));
        Assert.Empty(factory.Recorder.Events);
        await AssertStateAsync(updated, 0, 1, firstJob, secondJob);

        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await AssertInjectedFailureAsync(() => contents.DeleteAsync(updated.Id, ct));
            await transaction.RollbackAsync(ct);
        }
        Assert.Empty(factory.Recorder.Events);
        await AssertStateAsync(updated, 0, 1, firstJob, secondJob);

        probe.Fail = false;
        Assert.True(await contents.DeleteAsync(updated.Id, ct));
        Assert.Equal([$"deleted:{updated.Id}"], factory.Recorder.Events);
        await AssertStateAsync(null, 0, 0, firstJob, secondJob, $"delete:{updated.Id}");

        async Task AssertStateAsync(Content? content, int originalCount, int updatedCount, params string[] jobs)
        {
            await using var read = site.CreateScope();
            var services = read.ServiceProvider;
            Assert.Equal(content, await services.GetRequiredService<IContentStore>().FindAsync("post", "atomic-content", ct));
            var terms = services.GetRequiredService<ITermStore>();
            Assert.Equal(originalCount, (await terms.GetAsync(originalTerm.Id, ct))!.Count);
            Assert.Equal(updatedCount, (await terms.GetAsync(updatedTerm.Id, ct))!.Count);
            var queued = await services.GetRequiredService<IJobQueue>().QueryAsync(new JobQuery { Type = JobType }, ct);
            Assert.Equal(jobs, queued.Items.OrderBy(static job => job.Id).Select(static job => job.Payload.GetString()));
        }
    }

    private static async Task AssertInjectedFailureAsync(Func<Task> action) =>
        Assert.Equal(FailureMessage, (await Assert.ThrowsAsync<InvalidOperationException>(action)).Message);

    /// <summary>登记真实队列任务，并允许参与者在任务已保存后故意失败。</summary>
    public sealed class CommitProbePlugin : Plugin
    {
        /// <inheritdoc />
        public override void ConfigureServices(IServiceCollection services, PluginContext context)
        {
            services.AddSingleton<CommitProbe>();
            services.AddScoped<IContentCommitParticipant, CommitParticipant>();
        }

        /// <inheritdoc />
        public override void Configure(IShellBuilder shell) => shell.Jobs.Add<CommitJob, string>(JobType);
    }

    private sealed class CommitProbe
    {
        public bool Fail { get; set; }
    }

    private sealed class CommitParticipant(IJobQueue queue, CommitProbe probe) : IContentCommitParticipant
    {
        public ValueTask PrepareSaveAsync(ContentSaved change, CancellationToken cancellationToken) =>
            EnqueueAsync($"save:{change.Content.Id}:{change.Content.Version}", cancellationToken);

        public ValueTask PrepareDeleteAsync(ContentRef content, CancellationToken cancellationToken) =>
            EnqueueAsync($"delete:{content.Id}", cancellationToken);

        private async ValueTask EnqueueAsync(string payload, CancellationToken cancellationToken)
        {
            await queue.EnqueueAsync(JobType, payload, cancellationToken: cancellationToken);
            if (probe.Fail)
                throw new InvalidOperationException(FailureMessage);
        }
    }

    private sealed class CommitJob : IJobHandler<string>
    {
        public Task HandleAsync(string payload, JobContext context) => Task.CompletedTask;
    }
}
