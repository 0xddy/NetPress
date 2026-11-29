using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Search;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Modules.Search;

/// <summary>
/// 内置站点搜索模块：
/// 启用时开放前台 <c>/search</c>、<c>/?s=</c> 路由与公开 <c>/api/v1/search</c> 端点，
/// 并负责监听术语与作者变更回写索引以及升级站点的首次本地索引自举；停用后关闭公开搜索入口。
/// </summary>
public sealed class SearchPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        shell.Hooks.On(TermHooks.Saved, static async (change, context) =>
        {
            if (change.Before is null || string.Equals(change.Before.Name, change.Term.Name, StringComparison.Ordinal))
            {
                return;
            }

            var manager = context.Services.GetService<ISearchIndexManager>();
            if (manager is not null)
            {
                await manager.ReindexByTermAsync(change.Term.Id, context.CancellationToken);
            }
        }, id: "reindex-term-renamed");

        shell.Hooks.On(TermHooks.Deleted, static async (_, context) =>
        {
            var manager = context.Services.GetService<ISearchIndexManager>();
            if (manager is not null)
            {
                await manager.EnqueueRebuildAsync(cancellationToken: context.CancellationToken);
            }
        }, id: "reindex-term-deleted");

        shell.Hooks.On(UserHooks.Saved, static async (change, context) =>
        {
            if (change.Before is null || string.Equals(change.Before.DisplayName, change.User.DisplayName, StringComparison.Ordinal))
            {
                return;
            }

            var manager = context.Services.GetService<ISearchIndexManager>();
            if (manager is not null)
            {
                await manager.ReindexByAuthorAsync(change.User.Id, context.CancellationToken);
            }
        }, id: "reindex-author-renamed");

        shell.Hooks.On(UserHooks.Deleted, static async (deleted, context) =>
        {
            var manager = context.Services.GetService<ISearchIndexManager>();
            if (manager is null)
            {
                return;
            }

            if (deleted.ReassignedTo is { } targetAuthorId and > 0)
            {
                await manager.ReindexByAuthorAsync(targetAuthorId, context.CancellationToken);
            }
            else
            {
                await manager.EnqueueRebuildAsync(cancellationToken: context.CancellationToken);
            }
        }, id: "reindex-author-deleted");

        shell.Hooks.On(ShellHooks.Ready, static async (_, context) =>
        {
            var provider = context.Services.GetService<ISearchProvider>();
            var manager = context.Services.GetService<ISearchIndexManager>();
            var contents = context.Services.GetService<IContentStore>();
            var types = context.Services.GetService<IContentTypeRegistry>();
            if (provider is null || manager is null || contents is null || types is null)
            {
                return;
            }

            // 启动自举仅针对本地可事务数据库引擎（<1ms），绝不在 Shell 启动期同步等待外部网络引擎健康探测。
            if (!provider.Capabilities.SupportsTransactionalIndexing)
            {
                return;
            }

            var status = await manager.GetStatusAsync(context.CancellationToken);
            if (!status.Healthy || status.DocumentCount is not 0)
            {
                return;
            }

            var publicTypes = types.All.Where(static t => t.IsPublic).Select(static t => t.Name).ToArray();
            if (publicTypes.Length == 0)
            {
                return;
            }

            var probe = await contents.QueryAsync(new ContentQuery
            {
                Types = publicTypes,
                Statuses = [ContentStatus.Published, ContentStatus.Private],
                Page = 1,
                PageSize = 1,
                NoCache = true,
            }, context.CancellationToken);
            if (probe.Total > 0)
            {
                await manager.EnqueueRebuildAsync(cancellationToken: context.CancellationToken);
            }
            else
            {
                // 全新空站点直接标记本地索引已初始化，避免后续首篇文章被钩子标为 Excluded 时误判为升级未建索。
                await manager.RebuildAsync(cancellationToken: context.CancellationToken);
            }
        }, id: "bootstrap-empty-index");
    }
}
