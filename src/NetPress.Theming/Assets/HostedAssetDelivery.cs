using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Kernel.Http;
using NetPress.Kernel.Shells;
using NetPress.Theming.Assemblies;

namespace NetPress.Theming.Assets;

/// <summary>复用宿主公开文件的地址。派生表示使用查询参数，CSS 和 JavaScript 仍从原目录解析相对引用。</summary>
internal sealed class HostedAssetDelivery : IDisposable
{
    internal const string VariantParameter = "__np_min";
    private const int MaximumTransformBytes = 2 * 1024 * 1024;
    private const int MaximumSourceHashCacheEntries = 2048;
    private const string VariantCacheControl = "public, max-age=31536000, immutable";
    private static readonly FileExtensionContentTypeProvider Types = new();
    private readonly List<Mount> _mounts = [];
    private readonly ConcurrentDictionary<(string Path, long Length, long ModifiedTicks), string> _sourceHashes = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> _inflight = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _shutdown = new();
    private int _disposed;

    internal HostedAssetDelivery(ShellBuildContext shell, IThemeExtensions extensions)
    {
        if (shell.HostServices.GetService<IWebHostEnvironment>() is { } environment)
        {
            _mounts.Add(new Mount("/_content", environment.WebRootFileProvider, false,
                environment.EnvironmentName == "Development" ? "no-cache" : "public, max-age=604800"));
        }
        foreach (var theme in ((ThemeExtensionRegistry)extensions).Chain)
            MountDirectory($"/_themes/{theme.Id}/{theme.AssetVersion}", theme.Path("assets"));
        foreach (var plugin in shell.Plugins)
            MountDirectory($"{AssetRegistry.PluginPrefix}{plugin.Id}/{plugin.Version.ToNormalizedString()}", Path.Combine(plugin.Directory, "wwwroot"));
    }

    private void MountDirectory(string path, string root)
    {
        if (Directory.Exists(root))
            _mounts.Add(new Mount(path, new PhysicalFileProvider(root), true, VariantCacheControl));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _shutdown.Cancel();
            _shutdown.Dispose();
        }
        foreach (var mount in _mounts)
        {
            if (mount.Owned && mount.Files is IDisposable provider)
                provider.Dispose();
        }
    }

    /// <summary>为页面队列生成当前表示的地址。受完整性保护的链接继续指向原始字节。</summary>
    internal async Task<Dictionary<string, string>?> LinksAsync(HttpContext http, IReadOnlyList<AssetDefinition> assets, CancellationToken token)
    {
        var transforms = http.RequestServices.GetServices<IPublicAssetTransformPolicy>().ToArray();
        if (transforms.Length == 0)
            return null;

        var urls = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var asset in assets)
        {
            if (!CanTransform(asset) || LocalPath(asset.Url) is not { } path || Find(path) is not { } source
                || await SelectTransformAsync(transforms, http, asset, token) is not { } selected
                || await GetSourceHashAsync(source.File, token) is not { } hashed)
            {
                continue;
            }
            var signature = Signature(asset, selected.Rule, hashed.Hash);
            urls[asset.Handle] = QueryHelpers.AddQueryString(PageAssets.Href(asset), VariantParameter, signature);
        }
        return urls;
    }

    /// <summary>使用与链接相同的选项读取派生文件，或对原始公开文件应用响应策略。</summary>
    internal async Task<bool> TryServeAsync(HttpContext http)
    {
        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
            return false;

        var isVariant = http.Request.Query.TryGetValue(VariantParameter, out var variant);
        if (Find(http.Request.Path) is not { } source)
        {
            if (!isVariant || !IsHostedPath(http.Request.Path))
                return false;
            RejectVariant(http.Response);
            return true;
        }

        var token = http.RequestAborted;
        var rule = await PublicResponseDelivery.SelectAsync(http, KindOf(source.ContentType), token);
        if (isVariant)
        {
            if (variant.Count == 1 && variant[0] is { Length: 64 } signature
                && await ResolveVariantAsync(http, source.File, signature, token) is { } content)
            {
                var output = Results.File(content, source.ContentType, lastModified: Modified(rule, source.File),
                    entityTag: ETag(rule, SHA256.HashData(content)), enableRangeProcessing: true);
                await SendAsync(http, source, rule, output);
            }
            else
            {
                RejectVariant(http.Response);
            }
            return true;
        }

        if (rule is null)
            return false;
        await using var stream = source.File.CreateReadStream();
        if (!stream.CanSeek)
            return false;
        EntityTagHeaderValue? tag = null;
        if (rule.ETag)
        {
            if (stream.Length <= MaximumTransformBytes)
            {
                tag = ETag(rule, await SHA256.HashDataAsync(stream, token));
                stream.Position = 0;
            }
            else
            {
                var stamp = FormattableString.Invariant($"\"{source.File.LastModified.UtcTicks:x}-{stream.Length:x}\"");
                tag = new EntityTagHeaderValue(stamp, isWeak: true);
            }
        }
        var original = Results.File(stream, source.ContentType, lastModified: Modified(rule, source.File),
            entityTag: tag, enableRangeProcessing: true);
        await SendAsync(http, source, rule, original);
        return true;
    }

    private static DateTimeOffset? Modified(PublicResponseRule? rule, IFileInfo file) =>
        rule is { LastModified: false } ? null : file.LastModified;

    private static EntityTagHeaderValue? ETag(PublicResponseRule? rule, ReadOnlySpan<byte> hash) =>
        rule is { ETag: false } ? null : new EntityTagHeaderValue("\"" + Convert.ToHexStringLower(hash) + "\"", isWeak: true);

    private static Task SendAsync(HttpContext http, Source source, PublicResponseRule? rule, IResult output)
    {
        http.Response.ContentType = source.ContentType;
        http.Response.OnStarting(static state =>
        {
            var (response, fallback) = ((HttpResponse, string))state;
            if (response.StatusCode is StatusCodes.Status200OK or StatusCodes.Status206PartialContent or StatusCodes.Status304NotModified)
                response.Headers.TryAdd(HeaderNames.CacheControl, fallback);
            return Task.CompletedTask;
        }, (http.Response, source.DefaultCacheControl));
        return PublicResponseDelivery.ExecuteAsync(http, rule, output.ExecuteAsync);
    }

    private static void RejectVariant(HttpResponse response)
    {
        response.StatusCode = StatusCodes.Status404NotFound;
        response.Headers.CacheControl = "no-store";
    }

    private static bool IsHostedPath(PathString path) => path.StartsWithSegments("/_themes", StringComparison.Ordinal)
        || path.StartsWithSegments("/_plugins", StringComparison.Ordinal)
        || path.StartsWithSegments("/_content", StringComparison.Ordinal);

    private static PublicResponseKind KindOf(string type) => type switch
    {
        "application/xml" or "text/xml" or "text/html" => PublicResponseKind.Document,
        _ when type.StartsWith("image/", StringComparison.Ordinal) || type.StartsWith("video/", StringComparison.Ordinal)
            || type.StartsWith("audio/", StringComparison.Ordinal) => PublicResponseKind.Media,
        _ => PublicResponseKind.Asset,
    };

    private Source? Find(PathString path)
    {
        foreach (var mount in _mounts)
        {
            if (!path.StartsWithSegments(mount.Path, StringComparison.Ordinal, out var rest))
                continue;
            var filePath = (mount.Owned ? rest.Value : path.Value)!;
            if (Types.TryGetContentType(filePath, out var mime)
                && mount.Files.GetFileInfo(filePath) is { Exists: true, IsDirectory: false } file)
            {
                return new Source(file, mime, mount.DefaultCacheControl);
            }
        }
        return null;
    }

    private static PathString? LocalPath(string url)
    {
        if (NetPress.Kernel.Http.UrlSafety.TryLocal(url) is not { } local)
            return null;
        var end = local.AsSpan().IndexOfAny('?', '#');
        return PathString.FromUriComponent(end < 0 ? local : local[..end]);
    }

    private static bool CanTransform(AssetDefinition asset) =>
        !asset.Attributes.Keys.Any(static key => key.Equals("integrity", StringComparison.OrdinalIgnoreCase));

    private static async ValueTask<(IPublicAssetTransformPolicy Policy, PublicAssetTransform Rule)?> SelectTransformAsync(
        IReadOnlyList<IPublicAssetTransformPolicy> transforms, HttpContext http, AssetDefinition asset, CancellationToken token)
    {
        foreach (var policy in transforms)
        {
            if (await policy.EvaluateAsync(http, asset, token) is { Lifetime: var lifetime } rule && lifetime > TimeSpan.Zero)
                return (policy, rule);
        }
        return null;
    }

    private static async Task<byte[]?> ReadSmallAsync(IFileInfo file, CancellationToken token)
    {
        if (file.Length is <= 0 or > MaximumTransformBytes)
            return null;
        try
        {
            await using var stream = file.CreateReadStream();
            var data = new byte[(int)file.Length];
            await stream.ReadExactlyAsync(data, token);
            return stream.ReadByte() < 0 ? data : null;
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async ValueTask<(string Hash, byte[]? Bytes)?> GetSourceHashAsync(IFileInfo file, CancellationToken token)
    {
        if (file.Length is <= 0 or > MaximumTransformBytes)
            return null;
        var physical = file.PhysicalPath;
        if (physical is { Length: > 0 } && _sourceHashes.TryGetValue((physical, file.Length, file.LastModified.UtcTicks), out var cachedHash))
            return (cachedHash, null);
        if (await ReadSmallAsync(file, token) is not { } bytes)
            return null;
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (physical is { Length: > 0 })
        {
            if (_sourceHashes.Count >= MaximumSourceHashCacheEntries)
                _sourceHashes.Clear();
            _sourceHashes[(physical, file.Length, file.LastModified.UtcTicks)] = hash;
        }
        return (hash, bytes);
    }

    private static string Signature(AssetDefinition asset, PublicAssetTransform rule, string contentHash)
    {
        var description = string.Create(CultureInfo.InvariantCulture, $"{asset.Kind}:{asset.Handle}:{rule.Partition}:{contentHash}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(description)));
    }

    private async Task<byte[]?> ResolveVariantAsync(HttpContext http, IFileInfo file, string signature, CancellationToken token)
    {
        var services = http.RequestServices;
        var registry = services.GetRequiredService<IAssetRegistry>();
        var transforms = services.GetServices<IPublicAssetTransformPolicy>().ToArray();
        var candidates = registry.All.Where(asset => CanTransform(asset) && LocalPath(asset.Url) == http.Request.Path);
        (string Hash, byte[]? Bytes)? source = null;
        foreach (var asset in candidates)
        {
            if (await SelectTransformAsync(transforms, http, asset, token) is not { } selected)
                continue;
            source ??= await GetSourceHashAsync(file, token);
            if (source is not { } hashed)
                return null;
            if (string.Equals(signature, Signature(asset, selected.Rule, hashed.Hash), StringComparison.Ordinal))
                return await ReadOrTransformAsync(http, file, asset, selected.Policy, selected.Rule, signature, hashed.Bytes, token);
        }
        return null;
    }

    private async Task<byte[]?> ReadOrTransformAsync(HttpContext http, IFileInfo file, AssetDefinition asset, IPublicAssetTransformPolicy policy,
        PublicAssetTransform rule, string signature, byte[]? source, CancellationToken token)
    {
        var store = rule.StoreKey is { } name ? http.RequestServices.GetKeyedService<IOutputCacheStore>(name)
            : http.RequestServices.GetService<IOutputCacheStore>();
        var cacheKey = "netpress:asset:v1:" + signature;
        try
        {
            if (store is not null && await store.GetAsync(cacheKey, token) is { Length: > 0 } cached)
            {
                http.Response.Headers.Append("Cache-Status", "NetPress-Asset; hit");
                return cached;
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
        {
            store = null;
        }

        if (Volatile.Read(ref _disposed) != 0)
            return null;

        if (!_inflight.TryGetValue(cacheKey, out var entry))
        {
            Lazy<Task<byte[]?>>? created = null;
            created = new Lazy<Task<byte[]?>>(
                () => RunVariantSingleFlightAsync(cacheKey, created!, async encodeToken =>
                {
                    var currentStore = store;
                    try
                    {
                        if (currentStore is not null && await currentStore.GetAsync(cacheKey, encodeToken) is { Length: > 0 } existing)
                            return existing;
                    }
                    catch (Exception error) when (!encodeToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
                    {
                        currentStore = null;
                    }

                    var bytes = source ?? await ReadSmallAsync(file, encodeToken);
                    if (bytes is null)
                        return null;
                    var transformed = policy.Transform(asset, bytes);
                    var result = transformed is { Length: > 0 } && transformed.Length < bytes.Length ? transformed : bytes;
                    try
                    {
                        if (currentStore is not null)
                            await currentStore.SetAsync(cacheKey, result, [], rule.Lifetime, encodeToken);
                    }
                    catch (Exception error) when (!encodeToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
                    {
                        // 变换结果仍可用于本次响应。
                    }
                    return result;
                }),
                LazyThreadSafetyMode.ExecutionAndPublication);
            entry = _inflight.GetOrAdd(cacheKey, created);
        }

        var produced = await entry.Value.WaitAsync(token);
        if (produced is null)
            return null;
        http.Response.Headers.Append("Cache-Status", "NetPress-Asset; fwd=uri-miss");
        return produced;
    }

    private async Task<byte[]?> RunVariantSingleFlightAsync(string cacheKey, Lazy<Task<byte[]?>> owner, Func<CancellationToken, Task<byte[]?>> factory)
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                return null;
            CancellationTokenSource budget;
            try
            {
                budget = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            using (budget)
            {
                budget.CancelAfter(TimeSpan.FromSeconds(60));
                return await factory(budget.Token);
            }
        }
        finally
        {
            _inflight.TryRemove(KeyValuePair.Create(cacheKey, owner));
        }
    }

    private sealed record Mount(PathString Path, IFileProvider Files, bool Owned, string DefaultCacheControl);
    private sealed record Source(IFileInfo File, string ContentType, string DefaultCacheControl);
}

internal sealed class HostedAssetPipeline : IShellPipelineContributor
{
    // 在静态文件中间件之前处理本 Shell 的公开物理文件。无策略时保留原有静态管线。
    public int Order => 94;

    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        var available = app.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        if (!available.IsService(typeof(IPublicResponsePolicy)) && !available.IsService(typeof(IPublicAssetTransformPolicy)))
            return;
        app.Use(async (http, next) =>
        {
            if (!await http.RequestServices.GetRequiredService<HostedAssetDelivery>().TryServeAsync(http))
                await next(http);
        });
    }
}
