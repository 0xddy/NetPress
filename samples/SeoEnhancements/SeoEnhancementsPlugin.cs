using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Samples.SeoEnhancements;

/// <summary>仅经 SDK 扩展站点地图和页面头部，不重复内置 SEO 的文章或页面结构化数据。</summary>
public sealed class SeoEnhancementsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Admin.Settings.Add(SeoEnhancementsSettings.Key, static page => page
            .Title("SEO 增强示例")
            .Description("控制分类法站点地图和公开单页的面包屑结构化数据。")
            .Fields(static fields => fields
                .Boolean("includeTaxonomies", "包含分类法站点地图", defaultValue: true)
                .Boolean("breadcrumbs", "输出面包屑 JSON-LD", defaultValue: true)));
        shell.Hooks.FilterAsync(SitemapHooks.IncludeTaxonomies, static async (include, _, context) =>
            include && (await SettingsAsync(context)).IncludeTaxonomies, id: "taxonomies");
        shell.Hooks.FilterAsync(RenderHooks.Head, static async (html, request, context) =>
            new Html(html.Value + await BreadcrumbsAsync(request, context)), id: "breadcrumbs");
    }

    private static async ValueTask<SeoEnhancementsSettings> SettingsAsync(HookContext context) =>
        await context.Services.GetRequiredService<ISettingStore>().GetAsync(SeoEnhancementsSettings.Key,
            SeoEnhancementsJsonContext.Default.SeoEnhancementsSettings, context.CancellationToken) ?? new SeoEnhancementsSettings();

    private static async ValueTask<string> BreadcrumbsAsync(IRequestContext request, HookContext context)
    {
        if (!request.IsSingular || request.IsFrontPage || request.Is404
            || request.Route.Path.StartsWith(ContentPreview.Prefix, StringComparison.Ordinal)
            || context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Request.Path.StartsWithSegments(ContentPreview.Prefix.TrimEnd('/')) == true
            || request.Content is not { Status: ContentStatus.Published, IsProtected: false } content
            || content.Type is not ("post" or "page"))
        {
            return string.Empty;
        }

        var services = context.Services;
        if (!(await SettingsAsync(context)).Breadcrumbs
            || !(await services.GetRequiredService<ISiteOptions>().ReadingAsync(context.CancellationToken)).SearchEngineVisible
            || services.GetRequiredService<IContentTypeRegistry>().Find(content.Type) is not { IsPublic: true })
        {
            return string.Empty;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current;
        var router = services.GetRequiredService<IPermalinkRouter>();
        if (router.PermalinkFor(content) is not { } permalink)
        {
            return string.Empty;
        }

        using var buffer = new MemoryStream();
        // 默认编码器转义 <、>、&，标题中的 </script> 无法提前结束脚本元素。
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("@context", "https://schema.org");
            writer.WriteString("@type", "BreadcrumbList");
            writer.WriteStartArray("itemListElement");
            Item(writer, 1, site.Name, site.Absolute(router.FrontPage()));
            Item(writer, 2, content.Title, site.Absolute(permalink));
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return "<script type=\"application/ld+json\">" + Encoding.UTF8.GetString(buffer.ToArray()) + "</script>\n";
    }

    private static void Item(Utf8JsonWriter writer, int position, string name, string url)
    {
        writer.WriteStartObject();
        writer.WriteString("@type", "ListItem");
        writer.WriteNumber("position", position);
        writer.WriteString("name", name);
        writer.WriteString("item", url);
        writer.WriteEndObject();
    }
}
