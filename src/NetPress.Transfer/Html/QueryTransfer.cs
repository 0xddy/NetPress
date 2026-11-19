using System.Globalization;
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
        "core/query-no-results" or "core/query-pagination-previous" or "core/query-pagination-numbers" or "core/query-pagination-next" or "core/query-total";

    internal static bool Container(string type) => type is "core/query" or "core/post-template" or "core/query-pagination" or "core/query-no-results";

    internal static JsonObject Import(string type, JsonObject? source, HtmlConvertOptions options)
    {
        source ??= new JsonObject();
        var attrs = Appearance(type, source);
        if (type == "core/query-total" && QuoteTransfer.Text(source, "displayType") is ("total-results" or "range-display") and var displayType)
            attrs["displayType"] = displayType;
        if (type is "core/query-pagination" or "core/query-no-results" && QuoteTransfer.Text(source, "align") is ("left" or "center" or "right") and var align)
            attrs["align"] = align;
        foreach (var field in type switch
        {
            "core/query" => new[] { "queryId", "tagName", "namespace", "enhancedPagination" },
            "core/query-pagination" => ["paginationArrow", "showLabel"],
            "core/query-pagination-previous" or "core/query-pagination-next" => ["label"],
            "core/query-pagination-numbers" => ["midSize"],
            _ => [],
        })
        {
            if (source.TryGetPropertyValue(field, out var value))
                attrs[field] = value?.DeepClone();
        }
        if (type != "core/query")
            return attrs;

        var supplied = source["query"] is JsonObject;
        var query = supplied ? (JsonObject)source["query"]!.DeepClone() : new JsonObject();
        foreach (var (field, fallback) in QueryFields)
        {
            if (!query.ContainsKey(field))
                query[field] = field == "perPage" ? null : field == "inherit" ? JsonValue.Create(!supplied) : fallback?.DeepClone();
            if (field != "author")
                attrs[field] = query[field]?.DeepClone();
        }
        attrs["query"] = query;
        var authors = Identifiers(query["author"], allowZero: false);
        attrs["author"] = authors.Length == 1 ? JsonValue.Create(authors[0]) : null;
        attrs["authors"] = authors.Length > 1 ? Array(authors) : new JsonArray();
        attrs["exclude"] = Array(Identifiers(query["exclude"], allowZero: false));
        attrs["parents"] = Array(Identifiers(query["parents"], allowZero: true));
        attrs["formats"] = query["format"] is JsonArray formats ? formats.DeepClone() : new JsonArray();
        attrs["termFilters"] = ImportTaxonomies(query);
        attrs["taxonomy"] = "";
        attrs["terms"] = "";

        // 比较在原站身份下进行；回调映射后的 ID 不能再与原快照相比较。
        if ((source["metadata"] as JsonObject)?["netpressQuery"] is JsonObject bridge &&
            bridge["version"] is JsonValue version && version.TryGetValue<int>(out var number) && number == 1 &&
            JsonNode.DeepEquals(source["query"], bridge["nativeQuery"]) && bridge["attributes"] is JsonObject original)
        {
            foreach (var field in FlatFields)
            {
                if (original.TryGetPropertyValue(field, out var value))
                    attrs[field] = value?.DeepClone();
            }
        }
        RemapFilters(attrs, options);
        if (!options.DeferQueryContentReferences && options.MapContentId is { } map)
            RemapContents(attrs, map);
        return attrs;
    }

    private static IEnumerable<string> FlatFields => QueryFields.Select(static pair => pair.Name).Concat(["taxonomy", "terms", "termFilters", "authors", "parents", "exclude", "formats"]);

    internal static void RemapFilters(JsonObject attrs, HtmlConvertOptions options)
    {
        if (options.MapAuthorId is { } mapAuthor)
        {
            MapOne(attrs, "author", mapAuthor);
            MapList(attrs["authors"] as JsonArray, mapAuthor);
            if (attrs["query"] is JsonObject query && query["author"] is { } author)
            {
                var ids = Identifiers(author, allowZero: false).Select(id => id > 0 ? mapAuthor(id) ?? -1 : id).ToArray();
                query["author"] = author is JsonArray ? Array(ids) : author is JsonValue value && value.TryGetValue<string>(out _) ? JsonValue.Create(string.Join(',', ids)) : ids.Length == 1 ? JsonValue.Create(ids[0]) : JsonValue.Create("");
            }
        }
        if (options.MapTermId is not { } mapTerm)
            return;
        if (attrs["termFilters"] is JsonArray filters)
        {
            foreach (var filter in filters.OfType<JsonObject>())
            {
                var taxonomy = TaxonomyNames.Export(QuoteTransfer.Text(filter, "taxonomy") ?? "category");
                MapList(filter["ids"] as JsonArray, id => mapTerm(taxonomy, id));
            }
        }
        if (attrs["query"] is JsonObject native)
        {
            foreach (var (taxonomy, ids) in TaxonomyArrays(native))
                MapList(ids, id => mapTerm(taxonomy, id));
        }
    }

    internal static void RemapContents(JsonObject attrs, Func<long, long?> map)
    {
        foreach (var field in new[] { "exclude", "parents" })
        {
            MapList(attrs[field] as JsonArray, map);
            if (attrs["query"] is JsonObject native)
                MapList(native[field] as JsonArray, map);
        }
    }

    private static JsonArray ImportTaxonomies(JsonObject query)
    {
        var filters = new JsonArray();
        foreach (var (taxonomy, ids) in TaxonomyArrays(query))
        {
            var excludes = (query["taxQuery"] as JsonObject)?["exclude"] is JsonObject excluded && ReferenceEquals(excluded[taxonomy], ids);
            filters.Add(new JsonObject { ["taxonomy"] = TaxonomyNames.Import(taxonomy), ["ids"] = Array(Identifiers(ids, allowZero: true)), ["exclude"] = excludes, ["includeChildren"] = false });
        }
        return filters;
    }

    private static IEnumerable<(string Taxonomy, JsonArray Ids)> TaxonomyArrays(JsonObject query)
    {
        if (query["taxQuery"] is JsonObject taxQuery)
        {
            if (taxQuery.Any(static field => field.Key is not ("include" or "exclude")))
            {
                foreach (var field in taxQuery.Where(static field => field.Value is JsonArray))
                    yield return (field.Key, (JsonArray)field.Value!);
            }
            else
            {
                foreach (var group in new[] { "include", "exclude" })
                {
                    if (taxQuery[group] is JsonObject taxonomyGroup)
                    {
                        foreach (var field in taxonomyGroup.Where(static field => field.Value is JsonArray))
                            yield return (field.Key, (JsonArray)field.Value!);
                    }
                }
            }
        }
        foreach (var (field, taxonomy) in new[] { ("categoryIds", "category"), ("tagIds", "post_tag") })
        {
            if (query[field] is JsonArray ids)
                yield return (taxonomy, ids);
        }
    }

    private static long[] Identifiers(JsonNode? source, bool allowZero)
    {
        var values = source is JsonArray array ? array : new JsonArray(source?.DeepClone());
        return values.OfType<JsonValue>().SelectMany(static value => value.TryGetValue<long>(out var id) ? [id] :
            value.TryGetValue<string>(out var text) ? text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static part => long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0) : [])
            .Where(id => allowZero ? id >= 0 : id > 0).Distinct().ToArray();
    }

    private static JsonArray Array(IEnumerable<long> values) => new(values.Select(static id => (JsonNode?)JsonValue.Create(id)).ToArray());

    private static bool TryIdentifier(JsonValue value, out long id) =>
        value.TryGetValue<long>(out id) || value.TryGetValue<string>(out var text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);

    /// <summary>私有正文沿用平铺值；仅为尚未具备平铺字段的原生配置补齐执行入口。</summary>
    internal static void FillMissingNativeFields(JsonObject attrs)
    {
        if (attrs["query"] is not JsonObject)
            return;
        var projected = Import("core/query", attrs, new HtmlConvertOptions());
        foreach (var field in FlatFields)
        {
            if (!attrs.ContainsKey(field) && projected.TryGetPropertyValue(field, out var value))
                attrs[field] = value?.DeepClone();
        }
    }

    private static void MapOne(JsonObject attrs, string field, Func<long, long?> map)
    {
        if (attrs[field] is JsonValue value && TryIdentifier(value, out var id) && id > 0)
            attrs[field] = map(id) ?? -1;
    }

    private static void MapList(JsonArray? array, Func<long, long?> map)
    {
        if (array is null)
            return;
        for (var index = 0; index < array.Count; index++)
        {
            if (array[index] is JsonValue value && TryIdentifier(value, out var id) && id > 0)
                array[index] = map(id) ?? -1;
        }
    }

    internal static IEnumerable<long> ReferencedAuthors(Block block)
    {
        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        return Identifiers(attrs["author"], false).Concat(Identifiers(attrs["authors"], false)).Concat(Identifiers((attrs["query"] as JsonObject)?["author"], false)).Distinct();
    }

    internal static async Task<long[]> ReferencedTermsAsync(Block block, ITermStore terms, CancellationToken cancellationToken)
    {
        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        var query = attrs["query"] is JsonObject native ? (JsonObject)native.DeepClone() : new JsonObject();
        if (await ExportTaxonomiesAsync(attrs, terms, cancellationToken).ConfigureAwait(false) is { } taxQuery)
            query["taxQuery"] = taxQuery;
        return TaxonomyArrays(query).SelectMany(static pair => Identifiers(pair.Ids, false)).Distinct().ToArray();
    }

    internal static async Task<(string? Attributes, string Html)> ExportAsync(Block block, string children, long? queryId, ITermStore terms, CancellationToken cancellationToken)
    {
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        var appearance = Appearance(block.Type, source);
        var common = TextBlockTransfer.Export(new Block { Type = "core/group", Attrs = JsonSerializer.SerializeToElement(appearance) }, groupContent: "", preserveGroupTypography: true);
        var attrs = common.Attributes is null ? new JsonObject() : JsonNode.Parse(common.Attributes)!.AsObject();
        // HTML/CSS 仍经安全规范化；注释中的布局扩展数据不能被通用 Group 二次投影丢弃。
        if (appearance["layout"] is JsonObject layout)
            attrs["layout"] = layout.DeepClone();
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
        if (block.Type == "core/query-total")
        {
            // 原生块省略默认显示方式。动态块没有保存外壳，锚点需留在注释属性里。
            if (QuoteTransfer.Text(source, "displayType") == "range-display")
                attrs["displayType"] = "range-display";
            if (appearance["anchor"] is { } anchor)
                attrs["anchor"] = anchor.DeepClone();
            return (attrs.Count > 0 ? attrs.ToJsonString() : null, "");
        }
        if (block.Type != "core/query")
        {
            attrs.Remove("tagName");
            return (attrs.ToJsonString(), Container(block.Type) ? children : "");
        }

        if (queryId is { } id)
            attrs["queryId"] = id;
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
        if (source["authors"] is JsonArray authors && !(source["author"] is JsonValue selectedAuthor && selectedAuthor.TryGetValue<long>(out var selectedId) && selectedId != 0))
            query["author"] = authors.Count > 0 ? authors.DeepClone() : JsonValue.Create("");
        foreach (var (field, nativeField) in new[] { ("parents", "parents"), ("exclude", "exclude"), ("formats", "format") })
        {
            if (source.TryGetPropertyValue(field, out var value))
                query[nativeField] = value?.DeepClone() ?? new JsonArray();
        }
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
        foreach (var field in FlatFields)
        {
            if (source.TryGetPropertyValue(field, out var value))
                original[field] = value?.DeepClone();
        }
        var savedMetadata = attrs["metadata"] as JsonObject ?? new JsonObject();
        var projection = new JsonObject { ["version"] = 1, ["attributes"] = original, ["nativeQuery"] = query.DeepClone() };
        if (WordPressQueryPagination.UsesWordPressPagination(block))
            projection["wordpressPagination"] = true;
        savedMetadata["netpressQuery"] = projection;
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
        var normalized = TextBlockTransfer.ImportGroup(source, null, preserveTypography: true, expandUniformSpacing: type == "core/query-total");
        if (source["layout"] is JsonObject rawLayout && normalized["layout"] is JsonObject layout)
        {
            var known = new HashSet<string>(StringComparer.Ordinal)
            {
                "type", "contentSize", "wideSize", "justifyContent", "orientation", "verticalAlignment", "flexWrap",
                "columnCount", "rowCount", "minimumColumnWidth", "autoFit", "isManualPlacement",
            };
            foreach (var field in rawLayout)
            {
                if (!known.Contains(field.Key))
                    layout[field.Key] = field.Value?.DeepClone();
            }
        }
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
        if (type == "core/query-total")
            allowed.UnionWith(["align", "textColor", "customTextColor"]);
        if (type is "core/post-template" or "core/query-total")
        {
            allowed.UnionWith(["padding", "border", "borderRadius"]);
            foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
                allowed.UnionWith(["padding" + side, "customPadding" + side, "margin" + side, "customMargin" + side, "border" + side]);
        }
        if (type == "core/post-template")
            allowed.UnionWith(["blockGap", "customBlockGap"]);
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
