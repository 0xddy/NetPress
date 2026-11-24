using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using NetPress.Kernel.Shells;
using NetPress.Themes;

namespace NetPress.Theming;

/// <summary>
/// 图案插入正文后仍可引用主题素材：稳定地址不包含安装包哈希，也不依赖该主题当前已启用。
/// 每次请求重新验证缓存；主题包升级后返回新素材。版本化的主题样式与脚本继续使用原静态管线。
/// </summary>
internal sealed class ThemeContentAssetsPipeline : IShellPipelineContributor
{
    private const string Prefix = "/_themes/";
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif", ".ico", ".svg",
        ".woff", ".woff2", ".ttf", ".otf", ".eot",
        ".mp3", ".wav", ".ogg", ".m4a",
        ".mp4", ".webm", ".ogv", ".vtt",
        ".css", ".txt",
    };

    /// <inheritdoc />
    public int Order => 98;

    /// <inheritdoc />
    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        var directory = context.HostServices.GetRequiredService<ThemeDirectory>().ForShell(context);
        var assetsRoots = new ConcurrentDictionary<string, (string CandidateDirectory, DateTime ManifestStamp, string? AssetsRoot)>(StringComparer.Ordinal);
        app.Use(async (http, next) =>
        {
            if (!(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) ||
                Find(directory, assetsRoots, http.Request.Path.Value) is not { } file || !ContentTypes.TryGetContentType(file, out var contentType))
            {
                await next(http);
                return;
            }

            var info = new FileInfo(file);
            var tag = new EntityTagHeaderValue(string.Create(CultureInfo.InvariantCulture, $"\"{info.LastWriteTimeUtc.Ticks:x}-{info.Length:x}\""));
            http.Response.Headers.CacheControl = "public,no-cache";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (Path.GetExtension(file).Equals(".svg", StringComparison.OrdinalIgnoreCase))
            {
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            }
            await Results.File(file, contentType, lastModified: new DateTimeOffset(info.LastWriteTimeUtc), entityTag: tag, enableRangeProcessing: true).ExecuteAsync(http);
        });
    }

    private static string? Find(
        ThemeDirectory directory,
        ConcurrentDictionary<string, (string CandidateDirectory, DateTime ManifestStamp, string? AssetsRoot)> assetsRoots,
        string? path)
    {
        if (path is null || !path.StartsWith(Prefix, StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }
        var parts = path[Prefix.Length..].Split('/');
        if (parts.Length < 3 || parts[1] != "current" || !ThemeManifest.IsValidId(parts[0]) ||
            parts.Skip(2).Any(static part => part.Length == 0 || part is "." or ".." || part.Contains(':', StringComparison.Ordinal)))
        {
            return null;
        }
        if (!AllowedExtensions.Contains(Path.GetExtension(parts[^1])))
        {
            return null;
        }
        var assetsRoot = ResolveAssetsRoot(directory, assetsRoots, parts[0]);
        if (assetsRoot is null)
        {
            return null;
        }
        var root = assetsRoot + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, Path.Combine(parts[2..])));
        if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
        {
            return null;
        }

        var fileInfo = new FileInfo(file);
        if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return null;
        }

        for (var dir = fileInfo.Directory; dir is not null && !dir.FullName.Equals(assetsRoot, StringComparison.OrdinalIgnoreCase); dir = dir.Parent)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
        }

        return file;
    }

    private static string? ResolveAssetsRoot(
        ThemeDirectory directory,
        ConcurrentDictionary<string, (string CandidateDirectory, DateTime ManifestStamp, string? AssetsRoot)> cache,
        string themeId)
    {
        var candidateDirectory = directory.CurrentDirectory(themeId) ?? Path.Combine(directory.Root, themeId);
        var manifestPath = Path.Combine(candidateDirectory, ThemeDirectory.ManifestFileName);
        var manifestStamp = File.Exists(manifestPath) ? File.GetLastWriteTimeUtc(manifestPath) : DateTime.MinValue;
        if (cache.TryGetValue(themeId, out var cached) &&
            string.Equals(cached.CandidateDirectory, candidateDirectory, StringComparison.Ordinal) &&
            cached.ManifestStamp == manifestStamp)
        {
            return cached.AssetsRoot;
        }

        if (cache.Count > 128)
        {
            cache.Clear();
        }

        var resolved = directory.Find(themeId) is { } theme ? Path.GetFullPath(theme.Path("assets")) : null;
        cache[themeId] = (candidateDirectory, manifestStamp, resolved);
        return resolved;
    }
}
