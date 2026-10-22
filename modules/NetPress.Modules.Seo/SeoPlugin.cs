using NetPress.Rendering;

namespace NetPress.Modules.Seo;

/// <summary>SEO：在 <c>{% head %}</c> 末尾出 robots、Open Graph / Twitter 卡片与 JSON-LD；设置存 <c>netpress.seo</c>。标题、description、canonical 由核心出。</summary>
public sealed class SeoPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.FilterAsync(RenderHooks.Head, static async (html, request, context) => new Html(html.Value + await SeoHead.BuildAsync(request, context)), id: "head");
    }
}
