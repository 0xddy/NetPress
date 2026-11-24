using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Kernel.Http;

namespace NetPress.Media;

/// <summary>交付本地公开图片的协商表示。原件仍由现有静态文件管线处理。</summary>
internal static class PublicImageDelivery
{
    private const int MaximumSourceBytes = 20 * 1024 * 1024;
    private const string CacheKeyVersion = "netpress:image:v1:";

    internal static async Task<bool> TryServeAsync(HttpContext http, IFileInfo file, string sourceType, string defaultCacheControl)
    {
        if (sourceType is not ("image/jpeg" or "image/png"))
            return false;

        var token = http.RequestAborted;
        var selection = await SelectAsync(http, sourceType, token);
        if (selection is null)
            return false;
        VaryByAccept(http.Response);
        if (selection.ContentType is not { } target || string.Equals(target, sourceType, StringComparison.OrdinalIgnoreCase))
            return false;

        if (file.Length is <= 0 or > MaximumSourceBytes)
            return UseOriginal(http.Response);

        var services = http.RequestServices;
        var codec = services.GetRequiredService<PublicImageCodec>();
        byte[]? source = null;
        if (!codec.TryGetSourceHash(file, out var sourceHash))
        {
            source = await ReadSourceAsync(file, token);
            if (source is null)
                return UseOriginal(http.Response);
            sourceHash = Convert.ToHexStringLower(SHA256.HashData(source));
            codec.RememberSourceHash(file, sourceHash);
        }

        var key = Key(sourceHash, sourceType, target, selection);
        var store = selection.StoreKey is { } name ? services.GetKeyedService<IOutputCacheStore>(name) : services.GetService<IOutputCacheStore>();
        var encoded = await GetCachedAsync(store, key, token);
        var hit = encoded is not null;
        if (encoded is null)
        {
            encoded = await codec.GetOrEncodeAsync(key, async encodeToken =>
            {
                var cached = await GetCachedAsync(store, key, encodeToken);
                if (cached is not null)
                    return cached;
                var bytes = source ?? await ReadSourceAsync(file, encodeToken);
                if (bytes is null)
                    return null;
                var result = await codec.EncodeAsync(bytes, sourceType, target, selection.Quality, encodeToken);
                if (result is not { Length: > 0 })
                    return null;
                if (selection.Lifetime > TimeSpan.Zero)
                    await CacheAsync(store, key, result, selection.Lifetime, encodeToken);
                return result;
            }, token);
            if (encoded is not { Length: > 0 })
                return UseOriginal(http.Response);
        }

        var response = http.Response;
        var rule = await PublicResponseDelivery.SelectAsync(http, PublicResponseKind.Media, token);
        response.Headers.TryAdd(HeaderNames.CacheControl, defaultCacheControl);
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.Append("Cache-Status", hit ? "NetPress-Image; hit" : "NetPress-Image; fwd=uri-miss");
        var validator = rule is { ETag: false } ? null : new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(encoded))}\"");
        var output = Results.File(encoded, target, entityTag: validator, enableRangeProcessing: true);
        await PublicResponseDelivery.ExecuteAsync(http, rule, output.ExecuteAsync);
        return true;
    }

    private static async ValueTask<PublicImageVariant?> SelectAsync(HttpContext http, string sourceType, CancellationToken cancellationToken)
    {
        foreach (var policy in http.RequestServices.GetServices<IPublicImageVariantPolicy>())
        {
            if (await policy.EvaluateAsync(http, sourceType, cancellationToken) is { } selection)
                return selection;
        }
        return null;
    }

    private static async ValueTask<byte[]?> ReadSourceAsync(IFileInfo file, CancellationToken cancellationToken)
    {
        var length = file.Length;
        if (length is <= 0 or > MaximumSourceBytes)
            return null;
        try
        {
            await using var stream = file.CreateReadStream();
            var bytes = new byte[(int)length];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            return stream.ReadByte() < 0 ? bytes : null;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async ValueTask<byte[]?> GetCachedAsync(IOutputCacheStore? store, string key, CancellationToken cancellationToken)
    {
        try
        {
            return store is not null && await store.GetAsync(key, cancellationToken) is { Length: > 0 } bytes ? bytes : null;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async ValueTask CacheAsync(IOutputCacheStore? store, string key, byte[] bytes, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        try
        {
            if (store is not null)
                await store.SetAsync(key, bytes, [], lifetime, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
        {
            // 新生成的表示仍可用于本次响应。
        }
    }

    private static string Key(string sourceHash, string sourceType, string target, PublicImageVariant selection)
    {
        var identity = FormattableString.Invariant($"{PublicImageCodec.Revision}:{sourceType}:{target}:{selection.Quality}:{selection.Partition}:{sourceHash}");
        return CacheKeyVersion + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static bool UseOriginal(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers.Append("Cache-Status", "NetPress-Image; fwd=bypass; detail=encoding-unavailable");
        return false;
    }

    private static void VaryByAccept(HttpResponse response)
    {
        var dimensions = response.Headers.GetCommaSeparatedValues(HeaderNames.Vary);
        if (!dimensions.Contains(HeaderNames.Accept, StringComparer.OrdinalIgnoreCase) && !dimensions.Contains("*", StringComparer.Ordinal))
            response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Accept);
    }
}
