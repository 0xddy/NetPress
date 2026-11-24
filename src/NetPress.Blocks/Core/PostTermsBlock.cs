using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Caching;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>文章关联术语的动态链接，前后缀保持独立富文本。</summary>
public sealed class PostTermsBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Block.GetString("term") is not { Length: > 0 } name ||
            context.Services.GetService<ITaxonomyRegistry>()?.Find(name) is not { IsPublic: true } taxonomy)
        {
            return Html.Empty;
        }
        var classes = "np-post-terms taxonomy-" + name;
        if (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } alignment)
            classes += " " + alignment;
        if (await PostData.CurrentAsync(context).ConfigureAwait(false) is not { Id: > 0 } content)
        {
            if (!context.Options.UseTemplateExamples)
                return Html.Empty;
            var translator = context.Services.GetService<IStringLocalizerFactory>()?.Create(taxonomy.PluginId, string.Empty) ?? PostData.Translator(context.Services);
            var label = name == "tag" ? PostData.Translator(context.Services)["PostTerms.Tags"].Value : translator[taxonomy.Label].Value;
            return new Html("<div" + context.Wrapper(classes) + ">" + Html.Escape(label) + "</div>\n");
        }
        if (context.Services.GetService<IPermalinkRouter>() is not { } router)
            return Html.Empty;
        context.AddCacheTag(CacheTags.Terms);
        context.AddCacheTag(CacheTags.Contents);
        var scope = context.Context.GetValueOrDefault(PostTermsReadScope.Key) as PostTermsReadScope ?? new PostTermsReadScope([]);
        var assigned = await scope.ReadAsync(context, content.Id).ConfigureAwait(false);
        var terms = assigned.GetValueOrDefault(name) ?? [];
        if (terms.Count == 0 && !(context.Options.Preview && context.Context.ContainsKey(BlockContextKeys.Query)))
            return Html.Empty;
        var items = terms.OrderBy(static term => term.Name, StringComparer.OrdinalIgnoreCase).ThenBy(static term => term.Id).ToArray();
        var links = items.Select(term => router.TermArchiveFor(term.Taxonomy, term.Slug)).ToArray();
        if (links.Any(static link => link is null))
            return Html.Empty;
        var sanitizer = context.Sanitizer();
        var html = new StringBuilder("<div").Append(context.Wrapper(classes)).Append('>');
        AppendAffix("prefix");
        if (items.Length == 0)
        {
            var key = name switch
            {
                "category" => NetPress.Localization.I18n.Mark("PostTerms.NoCategories"),
                "tag" => NetPress.Localization.I18n.Mark("PostTerms.NoTags"),
                _ => NetPress.Localization.I18n.Mark("TermsQuery.NoTerms"),
            };
            html.Append(Html.Escape(PostData.Translator(context.Services)[key].Value));
        }
        var separator = context.Block.GetString("separator") ?? ", ";
        if (separator is "" or "0")
            separator = " ";
        for (var index = 0; index < items.Length; index++)
        {
            var term = items[index];
            context.AddCacheTag("term:" + term.Id.ToString(CultureInfo.InvariantCulture));
            if (index > 0)
                html.Append("<span class=\"np-post-terms__separator\">").Append(Html.Escape(separator)).Append("</span>");
            html.Append("<a href=\"").Append(Html.Escape(links[index]!)).Append("\" rel=\"tag\">").Append(Html.Escape(term.Name)).Append("</a>");
        }
        AppendAffix("suffix");
        return new Html(html.Append("</div>\n").ToString());

        void AppendAffix(string attribute)
        {
            if (context.Block.GetString(attribute) is { Length: > 0 } value && value != "0")
            {
                html.Append("<span class=\"np-post-terms__").Append(attribute).Append("\">")
                    .Append(sanitizer.SanitizeBlockInline(value)).Append("</span>");
            }
        }
    }
}

/// <summary>一次渲染共享关联读取；查询页延迟批量加载，其余文章按 ID 共用单次结果。</summary>
internal sealed class PostTermsReadScope(IReadOnlyList<long> pageIds)
{
    internal const string Key = "netpress.postTermsReadScope";
    private readonly HashSet<long> _pageIds = [.. pageIds];
    private readonly Dictionary<long, Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>>> _single = [];
    private Task<IReadOnlyDictionary<long, IReadOnlyDictionary<string, IReadOnlyList<Term>>>>? _page;

    internal Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ReadAsync(BlockRenderContext context, long id) =>
        ReadAsync(context.Services, id, context.CancellationToken);

    internal async Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ReadAsync(IServiceProvider services, long id, CancellationToken cancellationToken)
    {
        if (services.GetService<ITermStore>() is not { } store)
            return new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);
        if (_pageIds.Contains(id))
        {
            _page ??= store.ForContentsAsync(pageIds, cancellationToken);
            var page = await _page.ConfigureAwait(false);
            return page.GetValueOrDefault(id) ?? new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);
        }
        if (!_single.TryGetValue(id, out var result))
            _single[id] = result = store.ForContentAsync(id, cancellationToken);
        return await result.ConfigureAwait(false);
    }
}
