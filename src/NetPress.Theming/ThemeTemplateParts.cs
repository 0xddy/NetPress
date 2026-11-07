using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Themes;
using NetPress.Theming.Liquid;
using NetPress.Users;

namespace NetPress.Theming;

internal sealed class ThemeTemplateParts(ThemeRuntime runtime, RegionStore regions, IHooks hooks, ICapabilityChecker capabilities, ICurrentUser user) : IThemeTemplateParts
{
    internal const string TemplateNamesKey = "netpress.templatePartNames";
    internal const string PrivacyKey = "netpress.templatePrivacyUrl";
    private const string ChainKey = "netpress.templatePartChain";

    public async ValueTask<Html?> RenderAsync(string name, BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var names = context.Context.GetValueOrDefault(TemplateNamesKey) as IReadOnlySet<string>;
        if (!runtime.CreateThemeView().Regions.ContainsKey(name) || names?.Contains(name) != true &&
            (!context.Options.Preview || !await capabilities.HasAsync(user.Principal, Capabilities.SiteThemes, context.CancellationToken)))
        {
            return null;
        }

        var chain = context.Context.GetValueOrDefault(ChainKey) as string[] ?? [];
        if (chain.Length >= 32 || chain.Contains(name, StringComparer.Ordinal))
            return null;

        context.AddCacheTag(CacheTags.Theme);
        var tree = await runtime.RegionContentAsync(regions, name, context.CancellationToken).ConfigureAwait(false);
        var html = tree is null ? Html.Empty : await context.RenderContentAsync(tree, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [ChainKey] = (string[])[.. chain, name],
        }).ConfigureAwait(false);
        if (context.Options.Page is PageContext { Request: { } request })
            html = hooks.Apply(RenderHooks.Region.For(name), html, new RegionArgs(name, request));

        var encoded = Html.Escape(name);
        var privacy = context.Block.GetString("className") == "site-footer" && context.Context.GetValueOrDefault(PrivacyKey) is string url
            ? $"<p class=\"privacy-policy\"><a class=\"privacy-policy-link\" href=\"{Html.Escape(url)}\">{Html.Escape(runtime.Translate("SiteOptions.PrivacyPolicy"))}</a></p>"
            : "";
        return new Html($"<div class=\"np-region np-region-{encoded}\" data-region=\"{encoded}\">{html.Value}</div>{privacy}");
    }
}
