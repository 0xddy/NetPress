using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer.Html;

/// <summary>查询循环的公开保存结构；模板只序列化一次，不执行查询或固化命中内容。</summary>
internal static class QueryTransfer
{
    private static readonly (string Name, JsonNode? Default)[] QueryFields =
    [
        ("postType", JsonValue.Create("post")), ("perPage", JsonValue.Create(10)),
        ("offset", JsonValue.Create(0)), ("pages", JsonValue.Create(0)),
        ("orderBy", JsonValue.Create("date")), ("order", JsonValue.Create("desc")),
        ("author", JsonValue.Create("")), ("search", JsonValue.Create("")),
        ("sticky", JsonValue.Create("")), ("inherit", JsonValue.Create(false)),
        ("excludeCurrent", JsonValue.Create(false)),
    ];

    internal static bool Matches(string type) => type is "core/query" or "core/post-template" or "core/query-pagination" or
        "core/query-no-results" or "core/query-pagination-previous" or "core/query-pagination-numbers" or "core/query-pagination-next";

    internal static bool Container(string type) => type is "core/query" or "core/post-template" or "core/query-pagination" or "core/query-no-results";

    internal static async Task<(string Attributes, string Html)> ExportAsync(Block block, string children, long? queryId, ITermStore terms, CancellationToken cancellationToken)
    {
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        var appearance = Appearance(block.Type, source);
        var common = TextBlockTransfer.Export(new Block { Type = "core/group", Attrs = JsonSerializer.SerializeToElement(appearance) }, groupContent: "", preserveGroupTypography: true);
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        if (block.Type is "core/query-pagination" or "core/query-no-results" && QuoteTransfer.Text(source, "align") is ("left" or "center" or "right") and var align)
            attrs["align"] = align;
        foreach (var field in block.Type switch
        {
            "core/query" => new[] { "tagName", "namespace", "enhancedPagination" },
            "core/query-pagination" => ["paginationArrow", "showLabel"],
            "core/query-pagination-previous" or "core/query-pagination-next" => ["label"],
            "core/query-pagination-numbers" => ["midSize"],
            _ => [],
        })
        {
            if (source.TryGetPropertyValue(field, out var value))
                attrs[field] = value?.DeepClone();
        }
        if (source["metadata"] is { } metadata)
            attrs["metadata"] = metadata.DeepClone();
        if (block.Type != "core/query")
        {
            attrs.Remove("tagName");
            return (attrs.ToJsonString(), Container(block.Type) ? children : "");
        }

        attrs["queryId"] = queryId;
        var query = source["query"] is JsonObject native ? (JsonObject)native.DeepClone() : new JsonObject();
        foreach (var (field, fallback) in QueryFields)
        {
            if (source.TryGetPropertyValue(field, out var value))
                query[field] = value?.DeepClone();
            else if (!query.ContainsKey(field))
                query[field] = fallback?.DeepClone();
        }
        if (query["author"] is null)
            query["author"] = "";
        query["exclude"] ??= new JsonArray();
        query["parents"] ??= new JsonArray();
        query["format"] ??= new JsonArray();
        var taxQuery = await ExportTaxonomiesAsync(source, terms, cancellationToken);
        if (taxQuery is not null)
            query["taxQuery"] = taxQuery;
        else if (!query.ContainsKey("taxQuery"))
            query["taxQuery"] = null;
        attrs["query"] = query;

        // 本站的 slug、后代开关和多条件原文保存在标准 metadata 中；原生编辑器会保留它。
        // 原生 query 是当前可执行投影，后续导入必须先比较它是否已被原生编辑器更改。
        var original = new JsonObject();
        foreach (var field in QueryFields.Select(static pair => pair.Name).Concat(["taxonomy", "terms", "termFilters"]))
        {
            if (source.TryGetPropertyValue(field, out var value))
                original[field] = value?.DeepClone();
        }
        var savedMetadata = attrs["metadata"] as JsonObject ?? new JsonObject();
        savedMetadata["netpressQuery"] = new JsonObject { ["version"] = 1, ["attributes"] = original, ["nativeQuery"] = query.DeepClone() };
        attrs["metadata"] = savedMetadata;

        using var document = new HtmlParser().ParseDocument(common.Html);
        var shell = document.Body!.FirstElementChild!;
        shell.ClassList.Remove("wp-block-group");
        shell.ClassList.Add("wp-block-query");
        var html = shell.OuterHtml;
        // 保留子块注释与安全富文本的原始保存串，不让 DOM 二次重写模板。
        return (attrs.ToJsonString(), html[..(html.IndexOf('>') + 1)] + children + "</" + shell.LocalName + ">");
    }

    private static JsonObject Appearance(string type, JsonObject source)
    {
        var normalized = TextBlockTransfer.ImportGroup(source, null, preserveTypography: true);
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "anchor", "className", "style", "customCss", "metadata" };
        if (type is "core/query" or "core/query-pagination" or "core/post-template")
            allowed.Add("layout");
        if (type is "core/query" or "core/query-pagination" or "core/post-template" or "core/query-no-results")
        {
            allowed.Add("align");
            allowed.Add("tagName");
        }
        if (type != "core/query")
        {
            foreach (var field in new[] { "fontSize", "customFontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "letterSpacing", "textTransform", "textDecoration", "backgroundColor", "customBackgroundColor", "gradient", "customGradient" })
                allowed.Add(field);
        }
        if (type is "core/query-pagination" or "core/query-no-results" or "core/post-template")
        {
            allowed.UnionWith(["textColor", "customTextColor", "elements"]);
            if (normalized["elements"] is JsonObject elements)
            {
                foreach (var field in elements.Select(static pair => pair.Key).Where(static key => key != "link").ToArray())
                    elements.Remove(field);
            }
        }
        if (type == "core/post-template")
        {
            allowed.UnionWith(["padding", "blockGap", "customBlockGap", "border", "borderRadius"]);
            foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
                allowed.UnionWith(["padding" + side, "customPadding" + side, "margin" + side, "customMargin" + side, "border" + side]);
        }
        foreach (var field in normalized.Select(static pair => pair.Key).Where(key => !allowed.Contains(key)).ToArray())
            normalized.Remove(field);
        return normalized;
    }

    private static async Task<JsonObject?> ExportTaxonomiesAsync(JsonObject source, ITermStore terms, CancellationToken cancellationToken)
    {
        var filters = source["termFilters"] is JsonArray configured ? (JsonArray)configured.DeepClone() : new JsonArray();
        if (QuoteTransfer.Text(source, "taxonomy") is { Length: > 0 } taxonomy && QuoteTransfer.Text(source, "terms") is { Length: > 0 } slugs)
        {
            filters.Insert(0, new JsonObject
            {
                ["taxonomy"] = taxonomy,
                ["slugs"] = new JsonArray(slugs.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static slug => (JsonNode?)JsonValue.Create(slug)).ToArray()), // i18n: ignore
                ["includeChildren"] = true,
            });
        }
        if (!source.ContainsKey("termFilters") && filters.Count == 0 && !source.ContainsKey("terms"))
            return null;
        var result = new JsonObject();
        var loaded = new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);
        foreach (var filter in filters.OfType<JsonObject>())
        {
            if (QuoteTransfer.Text(filter, "taxonomy") is not { Length: > 0 } name)
                continue;
            if (!loaded.TryGetValue(name, out var candidates))
            {
                candidates = (await terms.QueryAsync(TermQuery.For(name) with { Unpaged = true }, cancellationToken)).Items;
                loaded[name] = candidates;
            }
            var ids = filter["ids"] is JsonArray values ? values.OfType<JsonValue>().Select(static value => value.TryGetValue<long>(out var id) ? id : 0).Where(static id => id > 0).ToHashSet() : [];
            var wanted = filter["slugs"] is JsonArray names ? names.OfType<JsonValue>().Select(static value => value.TryGetValue<string>(out var slug) ? slug : "").ToHashSet(StringComparer.Ordinal) : [];
            ids.UnionWith(candidates.Where(term => wanted.Contains(term.Slug)).Select(static term => term.Id));
            var excludes = filter["exclude"] is JsonValue flag && flag.TryGetValue<bool>(out var exclude) && exclude;
            if (ids.Count == 0 && wanted.Count == 0 && filter["ids"] is not JsonArray { Count: > 0 })
                continue;
            if (filter["includeChildren"] is not JsonValue children || !children.TryGetValue<bool>(out var includeChildren) || includeChildren)
            {
                // 原生 query 固定 include_children=false；公开投影显式展开当前后代，原语义另存 metadata。
                var descendants = candidates.Where(static term => term.ParentId.HasValue).ToLookup(static term => term.ParentId!.Value);
                var pending = new Queue<long>(ids);
                while (pending.TryDequeue(out var parent))
                {
                    foreach (var term in descendants[parent])
                    {
                        if (ids.Add(term.Id))
                            pending.Enqueue(term.Id);
                    }
                }
            }
            var operation = excludes ? "exclude" : "include";
            var group = result[operation] as JsonObject ?? new JsonObject();
            var nativeName = TaxonomyNames.Export(name);
            if (group[nativeName] is JsonArray previous)
            {
                var earlier = previous.OfType<JsonValue>().Select(static value => value.TryGetValue<long>(out var id) ? id : 0).Where(static id => id > 0).ToHashSet();
                // NOT IN 的 AND 可合并为排除并集；包含条件仅在集合重复或包含时能等价收拢。
                if (excludes)
                    ids.UnionWith(earlier);
                else if (earlier.IsSubsetOf(ids))
                    ids = earlier;
                else if (!ids.IsSubsetOf(earlier))
                    throw new ContentException("同一分类法的多个独立包含条件尚不能投影为 WordPress 查询：" + name);
            }
            group[nativeName] = new JsonArray(ids.Order().DefaultIfEmpty(0).Select(static id => (JsonNode?)JsonValue.Create(id)).ToArray());
            result[operation] = group;
        }
        return result;
    }
}
