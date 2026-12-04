using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Admin;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Plugins.TurboCache;

/// <summary>NetPress 原生入口级极速缓存与 Core Web Vitals 优化插件。</summary>
public sealed class TurboCachePlugin : Plugin
{
    internal const string Id = "netpress.turbo-cache";
    internal const string Manage = "turbo-cache:manage";
    internal const string Purge = "turbo-cache:purge";
    internal const string AdminPath = "/admin/turbo-cache";

    private static readonly (string Suffix, string Key, string Label, int Order)[] AdminSections =
    [
        ("", "overview", "Overview & Presets", 10),
        ("/page-cache", "page-cache", "Page Cache", 20),
        ("/object-cache", "object-cache", "Object & Query", 30),
        ("/frontend", "frontend", "Frontend & CWV", 40),
        ("/media", "media", "Media & Images", 50),
        ("/cdn", "cdn", "CDN Acceleration", 60),
    ];

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<TurboSettingsSnapshot>();
        services.AddSingleton<TurboEdgeEngine>();
        services.AddSingleton<IFastPageCache>(static sp => sp.GetRequiredService<TurboEdgeEngine>());

        services.AddScoped<TurboSettingsStore>();
        services.AddScoped<TurboWarmer>();
        services.TryAddSingleton<ITurboCdnHttpSender, TurboCdnHttpSender>();
        services.AddScoped<TurboCdnService>();

        services.AddScoped<IPublicPageCachePolicy, TurboPagePolicy>();
        services.AddScoped<IPublicReadCachePolicy, TurboReadPolicy>();
        services.AddScoped<ISharedObjectCachePolicy, TurboObjectPolicy>();

        services.AddScoped<TurboAssetPolicy>();
        services.AddScoped<IPublicAssetTransformPolicy>(static sp => sp.GetRequiredService<TurboAssetPolicy>());
        services.AddScoped<IPublicResponsePolicy>(static sp => sp.GetRequiredService<TurboAssetPolicy>());
        services.AddScoped<IPublicDocumentTransform, TurboDocumentOptimizer>();
        services.AddScoped<IPublicImageVariantPolicy, TurboImagePolicy>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Capabilities.Add(Manage, "Manage TurboCache settings", CoreRoles.Administrator);
        shell.Capabilities.Add(Purge, "Purge TurboCache entries", CoreRoles.Administrator);

        shell.Admin.Menu.Add(Id, "TurboCache", null, icon: "trend", order: 80, capability: [Manage, Purge]);
        foreach (var (suffix, key, label, order) in AdminSections)
        {
            var url = AdminPath + suffix;
            shell.Admin.Pages.Module(new AdminModulePage
            {
                Url = url,
                Title = "TurboCache",
                Capabilities = [Manage, Purge],
                Module = "admin/turbo-cache.js",
                Style = "admin/turbo-cache.css",
                IsPluginSettings = suffix.Length == 0,
            });
            shell.Admin.Menu.AddChild(Id, Id + ":" + key, label, url, order: order, capability: [Manage, Purge]);
        }
        shell.Admin.Commands.Add(Id + ":dashboard", "TurboCache", AdminPath, icon: "trend", group: "Tools", Manage, Purge);

        shell.Assets.Script(TurboDocumentOptimizer.LazyBackgroundHandle, "wwwroot/front/lazy-background.js",
            attributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["defer"] = "true" });

        shell.Api.Map("v1", TurboApi.Map);
        shell.Jobs.AddRecurring<TurboScheduledWarmJob>(TurboWarmer.ScheduledJob, "0 * * * *");
        shell.Jobs.Add<TurboWarmBatchJob, TurboWarmBatchPayload>(TurboWarmer.BatchJob);

        shell.Hooks.On(ShellHooks.Ready, static (_, context) =>
            new ValueTask(context.Services.GetRequiredService<TurboSettingsStore>().InitializeAsync(context.CancellationToken)),
            id: "init-settings");

        shell.Hooks.On(RequestHooks.Resolved, static (resolved, context) =>
        {
            var http = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext;
            if (http?.Items[typeof(TurboPagePolicy)] is TurboConfiguration config && http.Features.Get<IPageCacheFeature>() is { } page)
            {
                var kind = resolved.Request.Route.Kind;
                if (kind is RouteKind.FrontPage or RouteKind.Singular
                    || (config.CacheArchives && kind is RouteKind.Archive or RouteKind.TermArchive or RouteKind.AuthorArchive or RouteKind.DateArchive))
                {
                    page.AddTag(config.Tag);
                }
                else
                {
                    page.Exclude();
                }
            }
            return ValueTask.CompletedTask;
        }, id: "public-pages");

        shell.Hooks.On(ContentHooks.Saved, static async (saved, context) =>
        {
            var nonPublicPost = string.Equals(saved.Content.Type, "post", StringComparison.Ordinal)
                && IsBuiltInNonPublicStatus(saved.Content.Status)
                && (saved.Before is null || IsBuiltInNonPublicStatus(saved.Before.Status));
            if (!nonPublicPost)
            {
                var settings = context.Services.GetRequiredService<TurboSettingsSnapshot>().Current;
                var structural = settings.SwrGraceSeconds == 0
                    || saved.Before is null
                    || !saved.Content.IsPublished
                    || saved.Before.Status != saved.Content.Status
                    || saved.Before.IsProtected != saved.Content.IsProtected
                    || !string.Equals(saved.Before.Password, saved.Content.Password, StringComparison.Ordinal)
                    || !string.Equals(saved.Before.Slug, saved.Content.Slug, StringComparison.Ordinal);

                if (structural)
                {
                    var engine = context.Services.GetRequiredService<TurboEdgeEngine>();
                    await engine.InvalidateByTagAsync(CacheTags.Content(saved.Content.Id), context.CancellationToken);
                    await engine.InvalidateByTagAsync(CacheTags.Type(saved.Content.Type), context.CancellationToken);
                    await engine.InvalidateByTagAsync(CacheTags.Contents, context.CancellationToken);
                }
            }

            await context.Services.GetRequiredService<TurboWarmer>().EnqueueContentWarmAsync(saved.Content, context.CancellationToken);
        }, id: "content-saved");

        shell.Hooks.On(ContentHooks.Deleted, static async (deleted, context) =>
        {
            var engine = context.Services.GetRequiredService<TurboEdgeEngine>();
            await engine.InvalidateByTagAsync(CacheTags.Content(deleted.Id), context.CancellationToken);
            await engine.InvalidateByTagAsync(CacheTags.Type(deleted.Type), context.CancellationToken);
            await engine.InvalidateByTagAsync(CacheTags.Contents, context.CancellationToken);
        }, id: "content-deleted");

        shell.Hooks.On(CommentHooks.Saved, static (saved, context) =>
            saved.Comment.IsApproved || saved.Before?.IsApproved == true
                ? context.Services.GetRequiredService<TurboEdgeEngine>()
                    .InvalidateByTagAsync(CacheTags.Content(saved.Comment.ContentId), context.CancellationToken)
                : ValueTask.CompletedTask,
            id: "comment-saved");

        shell.Hooks.On(CommentHooks.StatusChanged, static (changed, context) =>
            changed.From == CommentStatus.Approved || changed.To == CommentStatus.Approved
                ? context.Services.GetRequiredService<TurboEdgeEngine>()
                    .InvalidateByTagAsync(CacheTags.Content(changed.Comment.ContentId), context.CancellationToken)
                : ValueTask.CompletedTask,
            id: "comment-status");

        shell.Hooks.On(CommentHooks.Deleted, static (deleted, context) =>
            context.Services.GetRequiredService<TurboEdgeEngine>()
                .InvalidateByTagAsync(CacheTags.Contents, context.CancellationToken),
            id: "comment-deleted");
    }

    private static bool IsBuiltInNonPublicStatus(string status) =>
        status is ContentStatus.Draft or ContentStatus.Pending or ContentStatus.Scheduled or ContentStatus.Private or ContentStatus.Trashed;
}
