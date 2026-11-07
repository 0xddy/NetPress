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

    /// <inheritdoc />
    public int Order => 98;

    /// <inheritdoc />
    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        var directory = context.HostServices.GetRequiredService<ThemeDirectory>().ForShell(context);
        app.Use(async (http, next) =>
        {
            if (!(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) ||
                Find(directory, http.Request.Path.Value) is not { } file || !ContentTypes.TryGetContentType(file, out var contentType))
            {
                await next(http);
                return;
            }

            var info = new FileInfo(file);
            var tag = new EntityTagHeaderValue(string.Create(CultureInfo.InvariantCulture, $"\"{info.LastWriteTimeUtc.Ticks:x}-{info.Length:x}\""));
            http.Response.Headers.CacheControl = "public,no-cache";
            await Results.File(file, contentType, lastModified: new DateTimeOffset(info.LastWriteTimeUtc), entityTag: tag, enableRangeProcessing: true).ExecuteAsync(http);
        });
    }

    private static string? Find(ThemeDirectory directory, string? path)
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
        if (directory.Find(parts[0]) is not { } theme)
        {
            return null;
        }
        var root = Path.GetFullPath(theme.Path("assets")) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, Path.Combine(parts[2..])));
        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(file) ? file : null;
    }
}
