using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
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
        if (names?.Contains(name) != true &&
            (!context.Options.Preview || !await capabilities.HasAsync(user.Principal, Capabilities.SiteThemes, context.CancellationToken)))
        {
            return null;
        }

        var chain = context.Context.GetValueOrDefault(ChainKey) as string[] ?? [];
        if (chain.Length >= 32 || chain.Contains(name, StringComparer.Ordinal))
            return null;

        BlockTree? tree;
        if (runtime.CreateThemeView().Regions.ContainsKey(name))
        {
            context.AddCacheTag(CacheTags.Theme);
            tree = await runtime.RegionContentAsync(regions, name, context.CancellationToken).ConfigureAwait(false);
        }
        else if (runtime.Theme?.Id is { } theme && NavigationOverlayTemplate.ResolveSlug(name, theme) == name &&
            context.Services.GetService<IContentStore>() is { } contents &&
            await contents.FindAsync(TemplatePartContent.Type, TemplatePartContent.StorageSlug(theme, name), context.CancellationToken).ConfigureAwait(false) is { } part &&
            TemplatePartContent.Identify(part, theme) is { Slug: var slug } && slug == name)
        {
            context.AddCacheTag(CacheTags.Content(part.Id));
            tree = part.Body;
        }
        else
        {
            return null;
        }
        if (context.Options.Preview &&
            context.Context.GetValueOrDefault(BlockContextKeys.TemplatePartDraft) is KeyValuePair<string, BlockTree> draft &&
            draft.Key == name)
        {
            tree = draft.Value;
        }
        Dictionary<string, object?>? nestedContext = null;
        if (tree is not null)
        {
            HashSet<string>? childNames = names is not null ? new HashSet<string>(names, StringComparer.Ordinal) : null;
            if (childNames is not null)
            {
                foreach (var block in tree.Flatten())
                {
                    if (block.Type == "core/template-part" && block.GetString("slug") is { } childSlug)
                    {
                        childNames.Add(childSlug);
                    }
                }
            }

            nestedContext = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [ChainKey] = (string[])[.. chain, name],
                [BlockContextKeys.TemplatePartPreview] = context.Options.Preview,
            };
            if (childNames is not null)
            {
                nestedContext[TemplateNamesKey] = childNames;
            }
        }
        var html = tree is null ? Html.Empty : await context.RenderContentAsync(tree, nestedContext!).ConfigureAwait(false);
        if (context.Options.Page is PageContext { Request: { } request })
            html = hooks.Apply(RenderHooks.Region.For(name), html, new RegionArgs(name, request));

        var encoded = Html.Escape(name);
        var privacy = context.Block.GetString("className") == "site-footer" && context.Context.GetValueOrDefault(PrivacyKey) is string url
            ? $"<p class=\"privacy-policy\"><a class=\"privacy-policy-link\" href=\"{Html.Escape(url)}\">{Html.Escape(runtime.Translate("SiteOptions.PrivacyPolicy"))}</a></p>"
            : "";
        return new Html($"<div class=\"np-region np-region-{encoded}\" data-region=\"{encoded}\">{html.Value}</div>{privacy}");
    }
}
