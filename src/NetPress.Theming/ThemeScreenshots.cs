using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Themes;

namespace NetPress.Theming;

/// <summary>
/// 按主题目录 <c>assets/</c> 下的 <c>screenshot.*</c> 文件拼地址：与 <see cref="ServiceCollectionExtensions"/> 里
/// <c>ThemeAssetsPipeline</c> 的静态资源映射一致（<c>/_themes/{id}/{assetVersion}/…</c> 只出 <c>assets/</c> 目录下的文件），
/// 所以截图也只认这里；放在主题根目录的图不会被暴露，视为没有截图。版本段是 <see cref="ThemeInfo.AssetVersion"/>：同版本重装也换地址。
/// 没启用的主题的截图由 <see cref="ThemeScreenshotsPipeline"/> 出（静态资源管线只映射当前主题链）。
/// </summary>
/// <param name="directory">主题目录。</param>
public sealed class ThemeScreenshots(ThemeDirectory directory) : IThemeScreenshots
{
    /// <summary>认的截图文件名（按这个顺序找第一个存在的）。</summary>
    internal static readonly string[] FileNames = ["screenshot.png", "screenshot.jpg", "screenshot.jpeg", "screenshot.webp"];

    /// <inheritdoc />
    public string? Url(string themeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        if (directory.Find(themeId) is not { } theme)
        {
            return null;
        }

        var assets = theme.Path("assets");
        foreach (var name in FileNames)
        {
            if (File.Exists(Path.Combine(assets, name)))
            {
                return $"/_themes/{theme.Id}/{theme.AssetVersion}/{name}";
            }
        }

        return null;
    }
}

/// <summary>
/// 任何主题的截图：<c>/_themes/{id}/{assetVersion}/screenshot.(png|jpg|jpeg|webp)</c> 运行时按 <see cref="ThemeDirectory.Find"/> 找文件（新装的主题不用重建 Shell 也有），
/// 版本段对不上（旧地址）或文件不存在交给后面的静态资源管线（通常 404）。缓存头同主题资源：一年 immutable。排在 <c>ThemeAssetsPipeline</c>（Order 100）之前。
/// </summary>
public sealed class ThemeScreenshotsPipeline : IShellPipelineContributor
{
    private const string Prefix = "/_themes/";

    /// <inheritdoc />
    public int Order => 99;

    /// <inheritdoc />
    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(context);
        var directory = context.HostServices.GetRequiredService<ThemeDirectory>().ForShell(context);
        app.Use(async (http, next) =>
        {
            if (!(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) || Match(directory, http.Request.Path.Value) is not { } file)
            {
                await next(http);
                return;
            }

            http.Response.ContentType = ContentTypeOf(file);
            http.Response.ContentLength = new FileInfo(file).Length;
            http.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
            if (HttpMethods.IsHead(http.Request.Method))
            {
                return;
            }

            await http.Response.SendFileAsync(file, http.RequestAborted);
        });
    }

    /// <summary>请求路径对应的截图文件；不是截图地址、主题不存在、版本段不对或文件不存在为 <see langword="null"/>。</summary>
    private static string? Match(ThemeDirectory directory, string? path)
    {
        if (path is null || !path.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = path[Prefix.Length..].Split('/');
        if (parts.Length != 3 || !ThemeScreenshots.FileNames.Contains(parts[2], StringComparer.Ordinal) || !ThemeManifest.IsValidId(parts[0]))
        {
            return null;
        }

        if (directory.Find(parts[0]) is not { } theme || !string.Equals(theme.AssetVersion, parts[1], StringComparison.Ordinal))
        {
            return null;
        }

        var file = Path.Combine(theme.Path("assets"), parts[2]);
        return File.Exists(file) ? file : null;
    }

    private static string ContentTypeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => "image/jpeg",
    };
}
