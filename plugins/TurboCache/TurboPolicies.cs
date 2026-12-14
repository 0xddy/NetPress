using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Media;
using NUglify;
using NUglify.Css;
using NUglify.JavaScript;

namespace NetPress.Plugins.TurboCache;

internal sealed class TurboPagePolicy(TurboSettingsStore settings, TurboSettingsSnapshot snapshot) : IPublicPageCachePolicy
{
    public IReadOnlyCollection<string>? GetActiveStoreKeys()
    {
        if (!snapshot.IsInitialized)
            return null;
        var config = snapshot.Current;
        if (!config.Enabled || config.Generation == Guid.Empty || string.Equals(config.Storage, "memory", StringComparison.Ordinal))
            return Array.Empty<string>();
        return [config.Storage];
    }

    public async ValueTask<PublicPageCacheRule?> EvaluateAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled || config.Generation == Guid.Empty || config.LifetimeSeconds is < 1 or > 86400)
            return null;

        if (TurboPathRules.IsExcluded(http.Request.Path.Value ?? "/", config.ExcludedPaths))
            return new PublicPageCacheRule(TimeSpan.Zero);

        var variant = RequestCacheGroups.Select(http, config.RequestGroups);
        if (variant.Bypass)
            return new PublicPageCacheRule(TimeSpan.Zero);

        var vary = TurboReadPolicy.Vary(http, config.RequestGroups);
        var partition = TurboPresets.BuildPartition(config, variant.Partition);
        http.Items[typeof(TurboPagePolicy)] = config;

        var allowSwr = config.SwrGraceSeconds > 0
            && variant.Partition.Length == 0
            && !http.Request.PathBase.HasValue
            && http.Request.Headers.Authorization.Count == 0
            && http.User.Identity?.IsAuthenticated != true
            && !http.Request.QueryString.HasValue;

        return new PublicPageCacheRule(TimeSpan.FromSeconds(config.LifetimeSeconds), partition)
        {
            StoreKey = config.Storage == "memory" ? null : config.Storage,
            PublicCookies = variant.Cookies,
            VaryByHeaders = vary,
            Tags = [config.Tag],
            KeepDuringEditorialChanges = allowSwr,
            StaleWhileRevalidate = allowSwr ? TimeSpan.FromSeconds(config.SwrGraceSeconds) : TimeSpan.Zero,
        };
    }
}

internal sealed class TurboReadPolicy(TurboSettingsStore settings) : IPublicReadCachePolicy
{
    internal static string[] Vary(HttpContext http, RequestCacheGroup[] groups)
    {
        var headers = groups.Where(static group => group.Enabled).Select(static group => group.Source switch
        {
            "user-agent" => "User-Agent",
            "referer" => "Referer",
            _ => "Cookie",
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        if (headers.Length != 0 && !http.Response.HasStarted)
        {
            var existing = http.Response.Headers.GetCommaSeparatedValues(HeaderNames.Vary);
            var missing = headers.Except(existing, StringComparer.OrdinalIgnoreCase).ToArray();
            if (missing.Length != 0)
                http.Response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, missing);
        }

        return headers;
    }

    public async ValueTask<PublicPageCacheRule?> EvaluateAsync(string area, HttpContext http, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        var enabled = area switch
        {
            PublicReadAreas.Query => config.QueryCacheEnabled,
            PublicReadAreas.Rest => config.RestCacheEnabled,
            PublicReadAreas.Fragment => config.FragmentCacheEnabled,
            _ => false,
        };
        if (!enabled)
            return null;

        if (http.Request.Query.ContainsKey("preview")
            || http.Request.Query.ContainsKey("password")
            || http.Request.Query["context"] == "edit"
            || (area == PublicReadAreas.Query && config.ExcludedQueryPaths.Length > 0
                && TurboPathRules.IsExcluded(http.Request.Path.Value ?? "/", config.ExcludedQueryPaths)))
        {
            return new PublicPageCacheRule(TimeSpan.Zero);
        }

        var variant = RequestCacheGroups.Select(http, config.RequestGroups);
        if (variant.Bypass)
            return new PublicPageCacheRule(TimeSpan.Zero);

        var vary = Vary(http, config.RequestGroups);
        return new PublicPageCacheRule(TimeSpan.FromSeconds(config.ReadLifetimeSeconds), $"{config.Generation:N}:{variant.Partition}")
        {
            StoreKey = config.Storage == "memory" ? null : config.Storage,
            PublicCookies = variant.Cookies,
            VaryByHeaders = vary,
        };
    }
}

internal sealed class TurboObjectPolicy(TurboSettingsStore settings) : ISharedObjectCachePolicy
{
    public async ValueTask<SharedObjectCacheRule?> EvaluateAsync(string groupId, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        var shared = config.ObjectCacheEnabled && !config.NonPersistentObjectGroups.Contains(groupId, StringComparer.Ordinal);
        return new SharedObjectCacheRule(
            shared ? TimeSpan.FromSeconds(Math.Clamp(config.ObjectLifetimeSeconds, 1, 86400)) : TimeSpan.Zero,
            config.Generation == Guid.Empty ? "" : config.Generation.ToString("N"));
    }
}

internal sealed class TurboAssetPolicy(TurboSettingsStore settings) : IPublicAssetTransformPolicy, IPublicResponsePolicy
{
    private const string Engine = "turbo-nuglify-1";
    private static readonly TimeSpan VariantLifetime = TimeSpan.FromDays(1);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async ValueTask<PublicAssetTransform?> EvaluateAsync(HttpContext http, AssetDefinition asset, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled || !IncludesType(config, asset))
            return null;

        return new PublicAssetTransform($"{Engine}:{config.Generation:N}", VariantLifetime)
        {
            StoreKey = config.Storage == "memory" ? null : config.Storage,
        };
    }

    public byte[]? Transform(AssetDefinition asset, ReadOnlyMemory<byte> content)
    {
        string source;
        try
        {
            var bytes = content.Span;
            source = Utf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        var output = asset.Kind switch
        {
            AssetKind.Style => Uglify.Css(source, settings: CssOptions()),
            AssetKind.Script => Uglify.Js(source, ScriptOptions()),
            _ => default,
        };
        return !output.HasErrors && !string.IsNullOrEmpty(output.Code) ? Utf8.GetBytes(output.Code) : null;
    }

    public async ValueTask<PublicResponseRule?> EvaluateAsync(HttpContext http, PublicResponseKind kind, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled)
            return null;

        var maxAge = kind switch
        {
            PublicResponseKind.Document => config.BrowserMaxAgeSeconds > 0 ? TimeSpan.FromSeconds(config.BrowserMaxAgeSeconds) : TimeSpan.Zero,
            _ => TimeSpan.FromSeconds(Math.Clamp(config.AssetMaxAgeSeconds, 0, 31536000)),
        };

        return new PublicResponseRule
        {
            MaxAge = maxAge,
            Expires = maxAge > TimeSpan.Zero,
            ETag = true,
            LastModified = true,
            Gzip = config.PrecompressGzip,
            Brotli = config.PrecompressBrotli,
        };
    }

    internal static CssSettings CssOptions() => new()
    {
        CommentMode = CssComment.Important,
        MinifyExpressions = false,
        DecodeEscapes = false,
    };

    internal static CodeSettings ScriptOptions() => new()
    {
        LocalRenaming = LocalRenaming.KeepAll,
        EvalTreatment = EvalTreatment.MakeAllSafe,
        PreserveFunctionNames = true,
        RemoveFunctionExpressionNames = false,
        RemoveUnneededCode = false,
        ReorderScopeDeclarations = false,
        IgnorePreprocessorDefines = true,
        StripDebugStatements = false,
    };

    private static bool IncludesType(TurboConfiguration config, AssetDefinition asset)
    {
        var path = asset.Url.AsSpan();
        var suffix = path.IndexOfAny('?', '#');
        if (suffix >= 0)
            path = path[..suffix];

        return asset.Kind switch
        {
            AssetKind.Style => config.MinifyCss && path.EndsWith(".css", StringComparison.OrdinalIgnoreCase),
            AssetKind.Script when !asset.Attributes.TryGetValue("type", out var type)
                || string.Equals(type, "text/javascript", StringComparison.OrdinalIgnoreCase)
                => config.MinifyJs && path.EndsWith(".js", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }
}

internal sealed class TurboImagePolicy(TurboSettingsStore settings) : IPublicImageVariantPolicy
{
    private const string Avif = "image/avif";
    private const string Webp = "image/webp";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    public async ValueTask<PublicImageVariant?> EvaluateAsync(HttpContext http, string sourceContentType, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.Enabled || (!config.WebpEnabled && !config.AvifEnabled)
            || string.Equals(http.Request.Query["type"], "original", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var output = Choose(http.Request.Headers.Accept, sourceContentType, config);
        return new PublicImageVariant(output, config.Generation.ToString("N"), Lifetime)
        {
            Quality = Math.Clamp(config.ImageQuality, 40, 100),
            StoreKey = config.Storage == "memory" ? null : config.Storage,
        };
    }

    private static string? Choose(IList<string> accept, string sourceContentType, TurboConfiguration config)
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
