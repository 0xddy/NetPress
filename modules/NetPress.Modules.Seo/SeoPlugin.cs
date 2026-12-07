using NetPress.Hooks;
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
        shell.Hooks.Takeover(RenderHooks.Metadata, static async (args, context) => Takeover.Handled(args.Defaults with
        {
            Extra = new Html(args.Defaults.Extra.Value + await SeoHead.BuildAsync(args.Request, args.Defaults, context)),
        }), priority: HookPriority.Late, id: "metadata");

        // 后台设置页（35 P23）：字段名 = SeoSettings 的 camelCase JSON 属性名，值存通用设置存储的同一行
        shell.Admin.Settings.Add(SeoSettings.Key, page => page
            .Title(I18n.Mark("SeoPlugin.SearchEngines"))
            .Description(I18n.Mark("SeoPlugin.ShareCardsStructuredDataAndIndexingRules"))
            .Order(10)
            .Fields(f => f
                .Boolean("openGraph", I18n.Mark("SeoPlugin.OutputOpenGraphAndTwitterCards"), defaultValue: true)
                .Boolean("structuredData", I18n.Mark("SeoPlugin.OutputJSONLDStructuredData"), defaultValue: true)
                .Text("twitterSite", I18n.Mark("SeoPlugin.TheSiteSXAccount"), maxLength: 50)
                .Text("defaultImage", I18n.Mark("SeoPlugin.DefaultShareImage"), maxLength: 500)
                .Boolean("noIndexSearch", I18n.Mark("SeoPlugin.DoNotIndexSearchResultPages"), defaultValue: true)
                .Boolean("noIndexPaged", I18n.Mark("SeoPlugin.DoNotIndexListPagesFromPageOn"))));
    }
}
