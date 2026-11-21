using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using NetPress.Media;

namespace NetPress.Plugins.TotalCache;

internal sealed class SiteImageVariantPolicy(ResourceDeliverySettingsStore settings) : IPublicImageVariantPolicy
{
    private const string Avif = "image/avif";
    private const string Webp = "image/webp";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    public async ValueTask<PublicImageVariant?> EvaluateAsync(HttpContext http, string sourceContentType, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.EncodesImages || string.Equals(http.Request.Query["type"], "original", StringComparison.OrdinalIgnoreCase))
            return null;

        var output = Choose(http.Request.Headers.Accept, sourceContentType, config);
        return new PublicImageVariant(output, config.Generation.ToString("N"), Lifetime)
        {
            Quality = config.ImageQuality,
            StoreKey = config.ImageStorage == "memory" ? null : config.ImageStorage,
        };
    }

    private static string? Choose(IList<string> accept, string sourceContentType, ResourceDeliverySettings config)
    {
        if (!MediaTypeHeaderValue.TryParseList(accept, out var preferences))
            return null;
        var avif = config.AvifEnabled ? Quality(preferences, Avif) ?? 0 : 0;
        var webp = config.WebpEnabled ? Quality(preferences, Webp) ?? 0 : 0;
        var original = Quality(preferences, sourceContentType) ?? Quality(preferences, "image/*") ?? Quality(preferences, "*/*") ?? 0;
        if (avif > 0 && avif >= webp && avif >= original)
            return Avif;
        return webp > 0 && webp >= original ? Webp : null;
    }

    private static double? Quality(IList<MediaTypeHeaderValue> preferences, string mimeType)
    {
        double? result = null;
        foreach (var preference in preferences)
        {
            if (preference.MediaType.Equals(mimeType, StringComparison.OrdinalIgnoreCase))
                result = Math.Min(result ?? 1, preference.Quality ?? 1);
        }
        return result;
    }
}
