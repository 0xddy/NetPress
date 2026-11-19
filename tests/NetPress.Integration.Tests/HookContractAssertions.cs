using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Testing;

namespace NetPress.Integration.Tests;

/// <summary>三库共用的插件钩子契约：提交后可见、顺序稳定、否决回滚和并发冲突不误发完成通知。</summary>
internal static class HookContractAssertions
{
    private const string ContentType = "hook-contract";

    internal sealed class Probe
    {
        public List<string> Events { get; } = [];
        public long[] ExpectedIds { get; set; } = [];
    }

    internal static async Task VerifyAsync(TestSite site, Probe probe, CancellationToken cancellationToken)
    {
        var groups = site.Services.GetRequiredService<IContentGroupCreator>();
        static ContentDraft Draft(string slug) => new(ContentType) { Slug = slug, Title = slug, Status = ContentStatus.Published };
        var pair = await groups.CreateGroupAsync(2, ids =>
        {
            probe.ExpectedIds = [.. ids];
            return [Draft("hook-first"), Draft("hook-second")];
        }, cancellationToken);
        Assert.Equal(probe.ExpectedIds, pair.Select(static content => content.Id));
        Assert.All(pair, static content => Assert.EndsWith(" normalized", content.Title, StringComparison.Ordinal));
        Assert.Equal([
            "normalize:hook-first", "saving:hook-first", "normalize:hook-second", "saving:hook-second",
            "saved:hook-first", "status:hook-first", "published:hook-first", "revision:hook-first",
            "saved:hook-second", "status:hook-second", "published:hook-second", "revision:hook-second",
        ], probe.Events);

        probe.Events.Clear();
        await Assert.ThrowsAsync<ContentException>(() => groups.CreateGroupAsync(2, ids =>
        {
            probe.ExpectedIds = [.. ids];
            return [Draft("hook-rollback"), Draft("hook-veto")];
        }, cancellationToken));
        Assert.Equal(["normalize:hook-rollback", "saving:hook-rollback", "normalize:hook-veto", "saving:hook-veto"], probe.Events);
        await using (var scope = site.CreateScope())
        {
            var reader = scope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var id in probe.ExpectedIds)
                Assert.Null(await reader.GetAsync(id, cancellationToken));
        }

        probe.ExpectedIds = [];
        probe.Events.Clear();
        await Assert.ThrowsAsync<ContentConflictException>(() => site.Content.SaveAsync(Draft("hook-first") with
        {
            Id = pair[0].Id,
            Version = pair[0].Version - 1,
        }, cancellationToken));
        Assert.Empty(probe.Events);
        Assert.True(await site.Content.DeleteAsync(pair[0].Id, cancellationToken));
        Assert.Equal(["deleted:hook-first"], probe.Events);
    }

    /// <summary>通过公开 SDK 登记钩子，不访问数据库方言或核心表。</summary>
    public sealed class ContractPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            shell.ContentTypes.Add(ContentType, type => type.Label("钩子契约").Supports(ContentFeature.Title | ContentFeature.Revisions));
            shell.Hooks.FilterAsync(ContentHooks.Normalize.For(ContentType), static (draft, _, context) =>
            {
                context.Services.GetRequiredService<Probe>().Events.Add("normalize:" + draft.Slug);
                return ValueTask.FromResult(draft with { Title = draft.Title + " normalized" });
            }, id: "contract-normalize");
            shell.Hooks.On(ContentHooks.Saving.For(ContentType), static (saving, context) =>
            {
                context.Services.GetRequiredService<Probe>().Events.Add("saving:" + saving.Draft.Slug);
                if (saving.Draft.Slug == "hook-veto")
                    saving.Veto("钩子拒绝第二条草稿");
                return ValueTask.CompletedTask;
            }, id: "contract-saving");
            shell.Hooks.On(ContentHooks.Saved.For(ContentType), static (saved, context) => ObserveAsync("saved", saved.Content.Ref, context), id: "contract-saved");
            shell.Hooks.On(ContentHooks.StatusChanged.For(ContentType), static (changed, context) => ObserveAsync("status", changed.Content.Ref, context), id: "contract-status");
            shell.Hooks.On(ContentHooks.Published.For(ContentType), static (published, context) => ObserveAsync("published", published.Content.Ref, context), id: "contract-published");
            shell.Hooks.On(ContentHooks.RevisionCreated.For(ContentType), static (revision, context) => ObserveAsync("revision", revision.Content, context), id: "contract-revision");
            shell.Hooks.On(ContentHooks.Deleted.For(ContentType), static (deleted, context) => ObserveAsync("deleted", deleted, context), id: "contract-deleted");
        }

        private static async ValueTask ObserveAsync(string kind, ContentRef content, HookContext context)
        {
            var probe = context.Services.GetRequiredService<Probe>();
            await using var scope = context.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var reader = scope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var id in probe.ExpectedIds)
                Assert.NotNull(await reader.GetAsync(id, context.CancellationToken));
            if (kind == "deleted")
            {
                Assert.Null(await reader.GetAsync(content.Id, context.CancellationToken));
                probe.Events.Add("deleted:hook-first");
            }
            else
            {
                var saved = await reader.GetAsync(content.Id, context.CancellationToken);
                Assert.NotNull(saved);
                probe.Events.Add(kind + ":" + saved.Slug);
            }
        }
    }
}
