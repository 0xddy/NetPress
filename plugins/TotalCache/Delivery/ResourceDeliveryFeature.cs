using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;

namespace NetPress.Plugins.TotalCache;

internal static class ResourceDeliveryFeature
{
    internal static void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<ResourceDeliverySettingsStore>();
        services.AddScoped<DeliveryAddress>();
        services.AddScoped<IPublicImageVariantPolicy, SiteImageVariantPolicy>();
        services.AddScoped<IPublicDocumentTransform, ResourceDocumentTransform>();
        services.AddSingleton<CdnHttp>();
        services.AddSingleton<CdnAdapterRegistry>();
        services.AddSingleton<ICdnEdgeProvider, CloudFrontCdnEdgeProvider>();
        services.AddSingleton<ICdnEdgeProvider, HttpEdgeProviders>();
        services.AddSingleton<ICdnObjectProvider, S3CdnObjectProvider>();
        services.AddSingleton<ICdnObjectProvider, AzureObjectProvider>();
        services.AddSingleton<ICdnObjectProvider, RackspaceCloudFilesObjectProvider>();
        services.AddSingleton<ICdnObjectProvider, GoogleDriveObjectProvider>();
        services.AddSingleton<ICdnObjectProvider, FtpCdnObjectProvider>();
        services.AddSingleton<CdnPurgeTransport>();
        services.AddScoped<CdnDeployment>();
        services.AddScoped<CdnPurgeService>();
        services.AddScoped<CdnMediaInvalidation>();
        services.AddScoped<CdnFullSiteDelivery>();
        services.AddScoped<CdnPublication>();
        services.AddScoped<CdnSourceClient>();
        services.AddScoped<CdnAssetInventory>();
        services.AddScoped<CdnPushSync>();
    }

    internal static void Register(IShellBuilder shell)
    {
        shell.Assets.Script(ResourceDocumentTransform.BackgroundHandle, "wwwroot/front/lazy-background.js",
            attributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["defer"] = "" });
        shell.Jobs.Add<CdnMediaPurgeJob, CdnPurgeBatch>(CdnMediaInvalidation.JobType);
        shell.Jobs.Add<CdnSyncJob, CdnSyncBatch>(CdnPushSync.JobType);
        shell.Hooks.On(MediaHooks.Uploaded, static (uploaded, context) =>
            context.Services.GetRequiredService<CdnMediaInvalidation>().InvalidateAsync([uploaded.Item], true, context.CancellationToken), id: "publish-media-to-cdn");
        shell.Hooks.On(MediaHooks.Updated, static (updated, context) => FilesChanged(updated.Before, updated.After)
            ? context.Services.GetRequiredService<CdnMediaInvalidation>().InvalidateAsync([updated.Before, updated.After], false, context.CancellationToken)
            : ValueTask.CompletedTask, id: "purge-changed-media");
        shell.Hooks.On(MediaHooks.Deleted, static (deleted, context) =>
            context.Services.GetRequiredService<CdnMediaInvalidation>().InvalidateAsync([deleted], false, context.CancellationToken), id: "purge-deleted-media");
        shell.Hooks.On(RequestHooks.Authenticated, static (http, context) =>
            context.Services.GetRequiredService<CdnFullSiteDelivery>().PrepareAsync(http, context.CancellationToken), id: "cdn-edge-delivery");
        shell.Hooks.On(RequestHooks.Resolved, static (resolved, context) =>
        {
            if (context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext is { } http)
                CdnFullSiteDelivery.SetRoute(http, resolved.Request.Route.Kind);
            return ValueTask.CompletedTask;
        }, id: "cdn-edge-route");
        shell.Hooks.On(ContentHooks.Saved, static (saved, context) => saved.Content.Status == ContentStatus.Published || saved.Before?.Status == ContentStatus.Published
            ? context.Services.GetRequiredService<CdnFullSiteDelivery>().EnqueueInvalidationAsync(context.CancellationToken)
            : ValueTask.CompletedTask, id: "cdn-content-changed");
        shell.Hooks.On(ContentHooks.Deleted, static (_, context) =>
            context.Services.GetRequiredService<CdnFullSiteDelivery>().EnqueueInvalidationAsync(context.CancellationToken), id: "cdn-content-deleted");
        shell.Hooks.On(CommentHooks.Saved, static (saved, context) => saved.Comment.Status == CommentStatus.Approved || saved.Before?.Status == CommentStatus.Approved
            ? context.Services.GetRequiredService<CdnFullSiteDelivery>().EnqueueInvalidationAsync(context.CancellationToken)
            : ValueTask.CompletedTask, id: "cdn-comments-changed");
        shell.Hooks.On(CommentHooks.Deleted, static (_, context) =>
            context.Services.GetRequiredService<CdnFullSiteDelivery>().EnqueueInvalidationAsync(context.CancellationToken), id: "cdn-comments-deleted");
        shell.Hooks.On(TermHooks.Saved, static (_, context) =>
            context.Services.GetRequiredService<CdnFullSiteDelivery>().EnqueueInvalidationAsync(context.CancellationToken), id: "cdn-terms-changed");
        shell.Hooks.On(TermHooks.Deleted, static (_, context) =>
            context.Services.GetRequiredService<CdnFullSiteDelivery>().EnqueueInvalidationAsync(context.CancellationToken), id: "cdn-terms-deleted");
        shell.Hooks.On(SettingsHooks.Changed, static (changed, context) => changed.Key.StartsWith(TotalCachePlugin.Id + ".", StringComparison.Ordinal)
            ? ValueTask.CompletedTask
            : context.Services.GetRequiredService<CdnFullSiteDelivery>().EnqueueInvalidationAsync(context.CancellationToken), id: "cdn-settings-changed");
    }

    private static bool FilesChanged(MediaItem before, MediaItem after) =>
        !string.Equals(before.Sha256, after.Sha256, StringComparison.Ordinal) ||
        !string.Equals(before.Url, after.Url, StringComparison.Ordinal) ||
        before.Variants.Count != after.Variants.Count ||
        before.Variants.Any(pair => !after.Variants.TryGetValue(pair.Key, out var variant) || variant != pair.Value);
}
