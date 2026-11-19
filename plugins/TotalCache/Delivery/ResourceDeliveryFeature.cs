using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Media;

namespace NetPress.Plugins.TotalCache;

internal static class ResourceDeliveryFeature
{
    internal static void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<ResourceDeliverySettingsStore>();
        services.AddScoped<DeliveryAddress>();
        services.AddScoped<IPublicImageVariantPolicy, SiteImageVariantPolicy>();
        services.AddScoped<IPublicDocumentTransform, ResourceDocumentTransform>();
        services.AddSingleton<CdnPurgeTransport>();
        services.AddScoped<CdnPurgeService>();
        services.AddScoped<CdnMediaInvalidation>();
    }

    internal static void Register(IShellBuilder shell)
    {
        shell.Assets.Script(ResourceDocumentTransform.BackgroundHandle, "wwwroot/front/lazy-background.js",
            attributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["defer"] = "" });
        shell.Jobs.Add<CdnMediaPurgeJob, CdnPurgeBatch>(CdnMediaInvalidation.JobType);
        shell.Hooks.On(MediaHooks.Updated, static (updated, context) => FilesChanged(updated.Before, updated.After)
            ? context.Services.GetRequiredService<CdnMediaInvalidation>().InvalidateAsync([updated.Before, updated.After], context.CancellationToken)
            : ValueTask.CompletedTask, id: "purge-changed-media");
        shell.Hooks.On(MediaHooks.Deleted, static (deleted, context) =>
            context.Services.GetRequiredService<CdnMediaInvalidation>().InvalidateAsync([deleted], context.CancellationToken), id: "purge-deleted-media");
    }

    private static bool FilesChanged(MediaItem before, MediaItem after) =>
        !string.Equals(before.Sha256, after.Sha256, StringComparison.Ordinal) ||
        !string.Equals(before.Url, after.Url, StringComparison.Ordinal) ||
        before.Variants.Count != after.Variants.Count ||
        before.Variants.Any(pair => !after.Variants.TryGetValue(pair.Key, out var variant) || variant != pair.Value);
}
