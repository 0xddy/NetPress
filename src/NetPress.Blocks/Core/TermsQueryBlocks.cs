using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>术语查询独立的原生属性；与文章查询的 query 对象分开保存。</summary>
internal sealed record TermsQuerySettings
{
    public int PerPage { get; set; } = 10;
    public string Taxonomy { get; set; } = "category";
    public string Order { get; set; } = "asc";
    public string OrderBy { get; set; } = "name";
    public IReadOnlyList<long> Include { get; set; } = [];
    public bool HideEmpty { get; set; } = true;
    public bool ShowNested { get; set; }
    public bool Inherit { get; set; }

    internal static TermsQuerySettings Read(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return new();
        return new TermsQuerySettings
        {
            PerPage = value.TryGetProperty("perPage", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var number) ? Math.Max(number, 0) : 10,
            Taxonomy = Text("taxonomy", "category"),
            Order = Text("order", "asc"),
            OrderBy = Text("orderBy", "name"),
            Include = value.TryGetProperty("include", out var include) && include.ValueKind == JsonValueKind.Array
                ? include.EnumerateArray().Select(static id => id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var result) ? result : 0).ToArray() : [],
            HideEmpty = Flag("hideEmpty", true),
            ShowNested = Flag("showNested", false),
            Inherit = Flag("inherit", false),
        };

        string Text(string key, string fallback) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() ?? fallback : fallback;
        bool Flag(string key, bool fallback) => value.TryGetProperty(key, out var item) && item.ValueKind is JsonValueKind.True or JsonValueKind.False ? item.GetBoolean() : fallback;
    }
}

/// <summary>术语查询容器；查询延后到模板使用，并在同一容器内共用结果。</summary>
public sealed class TermsQueryBlock : BlockRenderer
{
    internal const string FrameKey = "netpress.termsQueryFrame";

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Attrs.TryGetProperty("termQuery", out var value) ? TermsQuerySettings.Read(value) : new();
        var frame = new TermsQueryFrame(settings);
        var children = await context.RenderChildrenAsync(new Dictionary<string, object?>
        {
            [FrameKey] = frame,
            [BlockContextKeys.TermQuery] = JsonSerializer.SerializeToElement(settings, BlockRenderer.JsonOptions),
        }).ConfigureAwait(false);
        var tag = context.Block.GetString("tagName") is "main" or "section" or "aside" ? context.Block.GetString("tagName")! : "div";
        return new Html($"<{tag}{context.Wrapper("np-terms-query")}>\n{children.Value}</{tag}>\n");
    }
}

/// <summary>当前查询的延迟结果，不在不同查询容器间共享。</summary>
internal sealed class TermsQueryFrame(TermsQuerySettings settings)
{
    private Task<IReadOnlyList<Term>>? _result;

    internal Task<IReadOnlyList<Term>> ReadAsync(BlockRenderContext context) => _result ??= QueryAsync(context);

    private async Task<IReadOnlyList<Term>> QueryAsync(BlockRenderContext context)
    {
        if (context.Services.GetService<ITermStore>() is not { } store || context.Services.GetService<ITaxonomyRegistry>() is not { } taxonomies)
            return [];
        var archive = settings.Inherit && context.Services.GetService<IRequestContext>() is { IsTermArchive: true } request ? request.Term : null;
        var name = archive?.Taxonomy ?? settings.Taxonomy;
        if (string.IsNullOrWhiteSpace(name) || taxonomies.Find(name) is not { } taxonomy)
            return [];
        var include = settings.Include ?? [];
        var perPage = Math.Max(0, settings.PerPage);
        var descending = string.Equals(settings.Order, "desc", StringComparison.OrdinalIgnoreCase);
        var order = settings.OrderBy switch
        {
            "count" => descending ? TermOrder.CountDescending : TermOrder.Count,
            "slug" => descending ? TermOrder.SlugDescending : TermOrder.Slug,
            "description" => descending ? TermOrder.DescriptionDescending : TermOrder.Description,
            "id" or "term_id" => descending ? TermOrder.IdDescending : TermOrder.Id,
            _ => descending ? TermOrder.NameDescending : TermOrder.Name,
        };
        var query = TermQuery.For(name) with
        {
            HideEmpty = settings.HideEmpty,
            IncludeEmptyAncestors = taxonomy.Hierarchical,
            Order = order,
            PageSize = Math.Min(Math.Max(1, perPage), TermQuery.MaxPageSize),
            Unpaged = perPage == 0 || perPage > TermQuery.MaxPageSize,
        };
        if (archive is not null)
        {
            if (taxonomy.Hierarchical)
                query = settings.ShowNested ? query with { AncestorId = archive.Id } : query with { ParentId = archive.Id };
        }
        else if (include.Count > 0)
        {
            query = query with { Ids = include, Order = TermOrder.Include };
        }
        else if (taxonomy.Hierarchical && !settings.ShowNested)
        {
            query = query with { TopLevel = true };
        }
        var result = await store.QueryAsync(query, context.CancellationToken).ConfigureAwait(false);
        return perPage > TermQuery.MaxPageSize ? result.Items.Take(perPage).ToArray() : result.Items;
    }
}

/// <summary>按查询得到的术语平铺重复子树，并传入实体快照，避免每个叶子重新读取。</summary>
public sealed class TermTemplateBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var frame = context.Context.GetValueOrDefault(TermsQueryBlock.FrameKey) as TermsQueryFrame;
        if (frame is null && context.Context.GetValueOrDefault(BlockContextKeys.TermQuery) is JsonElement query)
            frame = new TermsQueryFrame(TermsQuerySettings.Read(query));
        if (frame is null)
            return Html.Empty;
        context.AddCacheTag(CacheTags.Terms);
        context.AddCacheTag(CacheTags.Contents);
        var items = await frame.ReadAsync(context).ConfigureAwait(false);
        if (items.Count == 0)
            return Html.Empty;
        var html = new StringBuilder("<ul").Append(context.Wrapper("np-term-template")).Append(">\n");
        foreach (var term in items)
        {
            TermData.Tag(context, term);
            var children = await context.RenderChildrenAsync(new Dictionary<string, object?>
            {
                [BlockContextKeys.TermId] = term.Id,
                [BlockContextKeys.Taxonomy] = term.Taxonomy,
                [BlockContextKeys.Term] = term,
            }).ConfigureAwait(false);
            html.Append("<li class=\"np-term-template__item term-").Append(term.Id.ToString(CultureInfo.InvariantCulture))
                .Append(" taxonomy-").Append(Html.Escape(term.Taxonomy)).Append("\">").Append(children.Value).Append("</li>\n");
        }
        return new Html(html.Append("</ul>\n").ToString());
    }
}

/// <summary>术语名称，以只读文本或归档链接输出。</summary>
public sealed class TermNameBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await TermData.CurrentAsync(context).ConfigureAwait(false) is not { } term)
            return Html.Empty;
        var level = Math.Clamp(context.Block.GetInt32("level"), 0, 6);
        var tag = level == 0 ? "p" : "h" + level.ToString(CultureInfo.InvariantCulture);
        var name = Html.Escape(term.Name);
        if (context.Block.GetBoolean("isLink") == true && context.Services.GetService<IPermalinkRouter>()?.TermArchiveFor(term.Taxonomy, term.Slug) is { } url)
            name = $"<a href=\"{Html.Escape(url)}\">{name}</a>";
        var css = TermData.Classes(context, "np-term-name");
        return new Html($"<{tag}{context.Wrapper(css)}>{name}</{tag}>\n");
    }
}

/// <summary>术语的直接文章数；零有效，默认圆括号。</summary>
public sealed class TermCountBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await TermData.CurrentAsync(context).ConfigureAwait(false) is not { } term)
            return Html.Empty;
        var value = term.Count.ToString(CultureInfo.InvariantCulture);
        value = (context.Block.GetString("bracketType") ?? "round") switch
        {
            "round" => "(" + value + ")",
            "square" => "[" + value + "]",
            "curly" => "{" + value + "}",
            "angle" => "&lt;" + value + "&gt;",
            _ => value,
        };
        return new Html($"<div{context.Wrapper("np-term-count")}>{value}</div>\n");
    }
}

/// <summary>当前术语描述；查询内保留原始结构，归档上下文沿用自动分段。</summary>
public sealed class TermDescriptionBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await TermData.CurrentAsync(context).ConfigureAwait(false) is not { Description: { Length: > 0 } description } || description == "0")
        {
            return context.Options.UseTemplateExamples
                ? new Html($"<div{context.Wrapper("np-term-description")}><p>{Html.Escape(PostData.Translator(context.Services)["TermsQuery.DescriptionPlaceholder"].Value)}</p></div>\n")
                : Html.Empty;
        }
        var html = context.Context.ContainsKey(BlockContextKeys.TermId) && context.Context.ContainsKey(BlockContextKeys.Taxonomy) ? description : FreeformBlock.Autop(description);
        html = (context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer()).SanitizeBlock(html);
        var css = TermData.Classes(context, "np-term-description");
        return new Html($"<div{context.Wrapper(css)}>{html}</div>\n");
    }
}

internal static class TermData
{
    internal static string Classes(BlockRenderContext context, string css) =>
        TextBlockClasses.For(context.Block.GetString("textAlign")) is { } alignment ? css + " " + alignment : css;

    internal static void Tag(BlockRenderContext context, Term term)
    {
        context.AddCacheTag(CacheTags.Terms);
        context.AddCacheTag(CacheTags.Contents);
        context.AddCacheTag("term:" + term.Id.ToString(CultureInfo.InvariantCulture));
    }

    internal static async ValueTask<Term?> CurrentAsync(BlockRenderContext context)
    {
        Term? term;
        if (context.Context.TryGetValue(BlockContextKeys.TermId, out var id) && context.Context.TryGetValue(BlockContextKeys.Taxonomy, out var taxonomy))
        {
            if (id is not long termId || taxonomy is not string name)
                return null;
            term = context.Context.GetValueOrDefault(BlockContextKeys.Term) is Term snapshot && snapshot.Id == termId && snapshot.Taxonomy == name
                ? snapshot
                : context.Services.GetService<ITermStore>() is { } store ? await store.GetAsync(termId, context.CancellationToken).ConfigureAwait(false) : null;
            if (term?.Taxonomy != name)
                return null;
        }
        else
        {
            term = context.Services.GetService<IRequestContext>() is { IsTermArchive: true } request ? request.Term : null;
        }
        if (term is not null)
            Tag(context, term);
        return term;
    }
}
