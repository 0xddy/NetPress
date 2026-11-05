using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>实时术语列表与下拉选择，按分类法、空项、层级及文章数设置输出。</summary>
public sealed class CategoriesBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var name = context.Block.GetString("taxonomy") ?? "category";
        if (context.Services.GetService<ITaxonomyRegistry>()?.Find(name) is not { IsPublic: true } taxonomy ||
            context.Services.GetService<ITermStore>() is not { } store || context.Services.GetService<IPermalinkRouter>() is not { } router)
        {
            return Html.Empty;
        }
        context.AddCacheTag(CacheTags.Terms);
        context.AddCacheTag(CacheTags.Contents);
        var translator = PostData.Translator(context.Services);
        var localizer = context.Services.GetService<Microsoft.Extensions.Localization.IStringLocalizerFactory>()?.Create(taxonomy.PluginId, "") ?? translator;
        var taxonomyLabel = localizer[taxonomy.Label].Value;
        var singular = localizer[taxonomy.ItemLabel.Length == 0 ? taxonomy.Label : taxonomy.ItemLabel].Value;
        var hierarchy = taxonomy.Hierarchical && context.Block.GetBoolean("showHierarchy") == true;
        var topLevel = taxonomy.Hierarchical && context.Block.GetBoolean("showOnlyTopLevel") == true;
        var showEmpty = context.Block.GetBoolean("showEmpty") == true;
        var showCounts = context.Block.GetBoolean("showPostCounts") == true;
        var dropdown = context.Block.GetBoolean("displayAsDropdown") == true;
        var terms = new List<Term>();
        for (var page = 1; ; page++)
        {
            var batch = await store.QueryAsync(TermQuery.For(name).Paged(page, TermQuery.MaxPageSize), context.CancellationToken).ConfigureAwait(false);
            terms.AddRange(batch.Items);
            if (page >= batch.TotalPages || batch.Items.Count == 0)
                break;
        }
        var byId = terms.ToDictionary(static term => term.Id);
        var visible = terms.Where(term => showEmpty || term.Count > 0).Select(static term => term.Id).ToHashSet();
        if (hierarchy && !showEmpty)
        {
            foreach (var term in terms.Where(static term => term.Count > 0))
            {
                var seen = new HashSet<long> { term.Id };
                var parent = term.ParentId;
                while (parent.HasValue && seen.Add(parent.Value) && byId.TryGetValue(parent.Value, out var ancestor))
                {
                    visible.Add(parent.Value);
                    parent = ancestor.ParentId;
                }
            }
        }
        var counts = showCounts && hierarchy && !context.Options.Preview
            ? await store.PublishedCountsAsync(name, includeDescendants: true, context.CancellationToken).ConfigureAwait(false)
            : terms.ToDictionary(static term => term.Id, static term => term.Count);
        var current = context.Services.GetService<IRequestContext>()?.Term;
        var roots = terms.Where(term => visible.Contains(term.Id) && (!topLevel || term.ParentId is null) &&
            (!hierarchy || term.ParentId is null || !visible.Contains(term.ParentId.Value))).ToArray();
        var classes = "np-block-categories np-block-categories-" + (dropdown ? "dropdown" : "list") + " np-block-categories-taxonomy-" + name;
        var html = new StringBuilder(dropdown ? "<div" : "<ul").Append(context.Wrapper(classes)).Append('>');
        if (dropdown)
        {
            var id = "np-categories-" + Guid.NewGuid().ToString("N");
            var label = context.Block.GetString("label");
            html.Append("<label class=\"np-block-categories__label");
            if (!context.Block.GetBoolean("showLabel", true))
                html.Append(" screen-reader-text");
            html.Append("\" for=\"").Append(Html.Escape(id)).Append("\">")
                .Append(label is null or "" or "0" ? Html.Escape(taxonomyLabel) : QuoteBlock.SanitizeCitation(label, context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer()))
                .Append("</label>");
            if (roots.Length > 0)
            {
                html.Append("<select id=\"").Append(Html.Escape(id)).Append("\" name=\"").Append(Html.Escape(name)).Append("\" class=\"np-categories-select\"><option value=\"\">")
                    .Append(Html.Escape(translator["TermsList.Select", singular].Value)).Append("</option>");
                if (!context.Options.Preview)
                    context.Services.GetService<CategoriesAssets>()?.Enqueue();
            }
        }
        var children = terms.Where(term => term.ParentId.HasValue && visible.Contains(term.Id)).ToLookup(static term => term.ParentId!.Value);
        var visited = new HashSet<long>();
        foreach (var term in roots)
            Append(term, 0);
        if (roots.Length == 0 && !dropdown)
            html.Append("<li class=\"cat-item-none\">").Append(Html.Escape(translator["TermsList.NoTerms", singular].Value)).Append("</li>");
        return new Html(html.Append(dropdown ? roots.Length > 0 ? "</select></div>\n" : "</div>\n" : "</ul>\n").ToString());

        void Append(Term term, int depth)
        {
            if (!visited.Add(term.Id))
                return;
            var url = router.TermArchiveFor(name, term.Slug);
            var title = term.Name.Length == 0 ? translator["PageList.NoTitle"].Value : term.Name;
            var count = showCounts ? " (" + counts.GetValueOrDefault(term.Id).ToString(CultureInfo.InvariantCulture) + ")" : "";
            if (dropdown)
            {
                html.Append("<option value=\"").Append(Html.Escape(url ?? "")).Append("\" class=\"level-").Append(depth.ToString(CultureInfo.InvariantCulture)).Append('"')
                    .Append(current?.Id == term.Id ? " selected" : "").Append('>').Append(string.Concat(Enumerable.Repeat("&#160;", depth * 3)))
                    .Append(Html.Escape(title + count)).Append("</option>");
            }
            else
            {
                html.Append("<li class=\"cat-item cat-item-").Append(term.Id.ToString(CultureInfo.InvariantCulture))
                    .Append(current?.Id == term.Id ? " current-cat" : "").Append("\"><a href=\"").Append(Html.Escape(url ?? ""))
                    .Append('"').Append(current?.Id == term.Id ? " aria-current=\"page\"" : "").Append('>').Append(Html.Escape(title)).Append("</a>").Append(count);
            }
            if (hierarchy && !topLevel && children.Contains(term.Id))
            {
                if (!dropdown)
                    html.Append("<ul class=\"children\">");
                foreach (var child in children[term.Id])
                    Append(child, depth + 1);
                if (!dropdown)
                    html.Append("</ul>");
            }
            if (!dropdown)
                html.Append("</li>");
        }
    }
}
