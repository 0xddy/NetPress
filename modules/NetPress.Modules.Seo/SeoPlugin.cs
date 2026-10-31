using NetPress.Localization;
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

        // 后台设置页（35 P23）：字段名 = SeoSettings 的 camelCase JSON 属性名，值存通用设置存储的同一行
        shell.Admin.Settings.Add(SeoSettings.Key, page => page
            .Title(I18n.Mark("搜索引擎"))
            .Description(I18n.Mark("分享卡片、结构化数据与收录规则。"))
            .Order(10)
            .Fields(f => f
                .Boolean("openGraph", I18n.Mark("输出 Open Graph 与 Twitter 卡片"), defaultValue: true)
                .Boolean("structuredData", I18n.Mark("输出 JSON-LD 结构化数据"), defaultValue: true)
                .Text("twitterSite", I18n.Mark("站点的 X 账号"), maxLength: 50)
                .Text("defaultImage", I18n.Mark("默认分享图"), maxLength: 500)
                .Boolean("noIndexSearch", I18n.Mark("搜索结果页不收录"), defaultValue: true)
                .Boolean("noIndexPaged", I18n.Mark("第 2 页起的列表页不收录"))));
    }
}
