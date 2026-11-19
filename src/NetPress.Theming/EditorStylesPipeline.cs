using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>
/// 编辑器画布的样式表 <c>/_np/editor/styles.css</c>（38 决定 4，所见即所得）：当前主题合并出的令牌与全局样式表，
/// 选择器全部改写到 <c>.npe-canvas</c> 之下（<see cref="CssScope"/>），再接主题链里各自的 <c>assets/editor.css</c>（父主题在前，也改写）。
/// 按内容出 ETag、<c>no-cache</c>：换主题、改全局样式后下一次打开编辑页就换。地址在后台的 <c>AdminImportMap.CanvasStyle</c> 里写死，两边要一致。
/// </summary>
public sealed class EditorStylesPipeline : IShellPipelineContributor
{
    /// <summary>样式表地址。</summary>
    public const string RoutePath = "/_np/editor/styles.css";

    /// <summary>画布的作用域选择器。</summary>
    public const string CanvasScope = ".npe-canvas";

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, string Css)> EditorFiles = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public int Order => 91;

    /// <inheritdoc />
    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Use(async (http, next) =>
        {
            if (!string.Equals(http.Request.Path.Value, RoutePath, StringComparison.Ordinal))
            {
                await next(http);
                return;
            }

            var runtime = http.RequestServices.GetRequiredService<ThemeRuntime>();
            var css = await BuildAsync(runtime, http.RequestAborted);
            var etag = "\"" + StyleCss.Hash(css) + "\"";
            http.Response.Headers.ETag = etag;
            http.Response.Headers.CacheControl = "private, no-cache";
            if (string.Equals(http.Request.Headers.IfNoneMatch.ToString(), etag, StringComparison.Ordinal))
            {
                http.Response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }

            http.Response.ContentType = "text/css; charset=utf-8";
            await http.Response.WriteAsync(css, http.RequestAborted);
        });
    }

    /// <summary>拼出画布样式表。</summary>
    /// <param name="runtime">当前主题运行时。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>样式表。</returns>
    public static async Task<string> BuildAsync(ThemeRuntime runtime, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var output = new StringBuilder(4096);
        output.Append("/* 画布样式：当前主题的令牌与全局样式，选择器已改写到 ").Append(CanvasScope).Append(" 之下 */\n");
        var parts = runtime.EditorStyleParts();
        if (parts.Tokens is { } tokens)
        {
            output.Append(CssScope.ScopeCanvas(tokens, CanvasScope));
        }

        output.Append(CssScope.ScopeCanvas(BlockBaseCss.Css, CanvasScope));
        if (parts.Theme is { } styles)
        {
            // 偏好开关只控制主题样式是否生效，不提高主题规则权重而覆盖作者的局部样式。
            output.Append(CssScope.ScopeCanvas(styles, CanvasScope + ":where(:not([data-np-theme-styles=\"false\"]))"));
        }
        if (parts.Presets is { } presets)
            output.Append(CssScope.ScopeCanvas(presets, CanvasScope));

        // 主题自己的编辑器样式：父主题在前、子主题在后，子主题能盖掉父主题
        foreach (var theme in runtime.Chain.Reverse())
        {
            var file = Path.Combine(theme.Directory, "assets", "editor.css");
            if (await ReadEditorCssAsync(file, cancellationToken) is { } css)
            {
                output.Append("/* ").Append(theme.Id).Append(" editor.css */\n").Append(CssScope.ScopeCanvas(css, CanvasScope + ":where(:not([data-np-theme-styles=\"false\"]))"));
            }
        }

        return output.ToString();
    }

    private static async Task<string?> ReadEditorCssAsync(string file, CancellationToken cancellationToken)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        var stamp = File.GetLastWriteTimeUtc(file);
        if (EditorFiles.TryGetValue(file, out var cached) && cached.Stamp == stamp)
        {
            return cached.Css;
        }

        var css = await File.ReadAllTextAsync(file, cancellationToken);
        EditorFiles[file] = (stamp, css);
        return css;
    }
}
