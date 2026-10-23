using System.Globalization;
using System.Text.Json;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>术语表格的一行。</summary>
/// <param name="Term">术语。</param>
/// <param name="Depth">层级深度（分层分类法按父子缩进）。</param>
/// <param name="EditUrl">切到左栏编辑这条的地址。</param>
/// <param name="CountUrl">数量列的地址（内容列表按这个术语筛选）；没有可挂的内容类型为 <see langword="null"/>。</param>
/// <param name="ViewUrl">前台归档地址；分类法不公开为 <see langword="null"/>。</param>
public sealed record TermListRow(Term Term, int Depth, string EditUrl, string? CountUrl, string? ViewUrl);

/// <summary>左栏表单里的一个自定义字段。</summary>
/// <param name="Field">字段定义。</param>
/// <param name="Name">表单控件名（<c>field.{名}</c>）。</param>
/// <param name="Value">回填的值。</param>
/// <param name="Checked">布尔字段是否选中。</param>
/// <param name="Options">选项字段的候选。</param>
public sealed record TermFormField(FieldDefinition Field, string Name, string? Value, bool Checked, IReadOnlyList<NpOption> Options);

/// <summary>术语页（35 P07）的数据：左栏新建 / 编辑表单，右栏列表。</summary>
public sealed record TermListModel
{
    /// <summary>分类法。</summary>
    public required TaxonomyDefinition Taxonomy { get; init; }

    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>页头标题。</summary>
    public required string Title { get; init; }

    /// <summary>返回链接（从某个内容类型的菜单进来时）。</summary>
    public string? BackUrl { get; init; }

    /// <summary>返回链接的文字。</summary>
    public string? BackLabel { get; init; }

    /// <summary>正在编辑的术语；新建为 <see langword="null"/>。</summary>
    public Term? Editing { get; init; }

    /// <summary>父术语下拉的候选（只有分层分类法；已去掉自己与后代）。</summary>
    public required IReadOnlyList<NpOption> Parents { get; init; }

    /// <summary>表单里的自定义字段。</summary>
    public required IReadOnlyList<TermFormField> Fields { get; init; }

    /// <summary>上一次保存没通过的原因。</summary>
    public required IReadOnlyList<string> Errors { get; init; }

    /// <summary>表格的行。</summary>
    public required IReadOnlyList<TermListRow> Rows { get; init; }

    /// <summary>当前页。</summary>
    public required TermPage Page { get; init; }

    /// <summary>排序：按数量。</summary>
    public required bool ByCount { get; init; }

    /// <summary>只看顶层。</summary>
    public required bool TopLevel { get; init; }

    /// <summary>隐藏空术语。</summary>
    public required bool HideEmpty { get; init; }

    /// <summary>清除筛选后的地址。</summary>
    public required string ClearUrl { get; init; }

    /// <summary>退出编辑态（左栏回到新建）的地址。</summary>
    public required string ClearEditUrl { get; init; }

    /// <summary>按名称排序的地址。</summary>
    public required string NameSortUrl { get; init; }

    /// <summary>按数量排序的地址。</summary>
    public required string CountSortUrl { get; init; }

    /// <summary>是否有筛选在生效。</summary>
    public bool IsFiltered => Query.Search is not null || TopLevel || HideEmpty;
}

/// <summary>组装术语页（35 P07）：列表的筛选与排序、分层缩进、数量列的筛选地址，以及左栏表单的回填与父术语候选。请求作用域。</summary>
public sealed class TermListService(ITermStore terms, IContentTypeRegistry types, IPermalinkRouter permalinks)
{
    /// <summary>查询串里「排序按数量」的值。</summary>
    public const string CountOrder = "count";

    /// <summary>组装。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<TermListModel> LoadAsync(TaxonomyDefinition taxonomy, ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(query);
        var label = Label(taxonomy);
        var byCount = query.Text("order") == CountOrder;
        var topLevel = taxonomy.Hierarchical && query.Text("topLevel") == "1";
        var hideEmpty = query.Text("hideEmpty") == "1";

        var page = await terms.QueryAsync(
            new TermQuery
            {
                Taxonomy = taxonomy.Name,
                Search = query.Search,
                TopLevel = topLevel,
                HideEmpty = hideEmpty,
                Page = query.Page,
                PageSize = query.PageSize,
                Order = byCount ? TermOrder.CountDescending : TermOrder.Name,
            },
            cancellationToken);

        // 数量列点进哪个内容类型的列表：菜单带来的 type，否则这个分类法挂的第一个类型
        var attached = types.All.Where(t => t.ShowInAdmin && taxonomy.AppliesTo(t)).ToList();
        var fromType = query.Text("type") is { } name ? attached.FirstOrDefault(t => t.Name == name) : null;
        var countType = fromType ?? attached.FirstOrDefault();

        var rows = new List<TermListRow>(page.Items.Count);
        foreach (var (term, depth) in Arrange(page.Items, taxonomy.Hierarchical && !byCount))
        {
            rows.Add(new TermListRow(
                term,
                depth,
                query.With("edit", term.Id.ToString(CultureInfo.InvariantCulture), resetPage: false),
                countType is null || term.Count == 0 ? null : AdminPaths.ContentList(countType.Name) + "?term." + taxonomy.Name + "=" + Uri.EscapeDataString(term.Slug),
                taxonomy.IsPublic ? permalinks.TermArchiveFor(taxonomy.Name, term.Slug) : null));
        }

        var editing = query.Number("edit") is { } id and > 0 ? await terms.GetAsync(id, cancellationToken) : null;
        if (editing is not null && editing.Taxonomy != taxonomy.Name)
        {
            editing = null;
        }

        return new TermListModel
        {
            Taxonomy = taxonomy,
            Query = query,
            Title = fromType is null ? label : fromType.Label + " · " + label,
            BackUrl = fromType is null ? null : AdminPaths.ContentList(fromType.Name),
            BackLabel = fromType?.Label,
            Editing = editing,
            Parents = taxonomy.Hierarchical ? await ParentsAsync(taxonomy, editing, cancellationToken) : [],
            Fields = BuildFields(taxonomy, editing),
            Errors = Errors(query),
            Rows = rows,
            Page = page,
            ByCount = byCount,
            TopLevel = topLevel,
            HideEmpty = hideEmpty,
            ClearUrl = query.Without(["q", "topLevel", "hideEmpty", "order", "error"]),
            ClearEditUrl = query.Without(["edit", "error"]),
            NameSortUrl = query.With("order", null),
            CountSortUrl = query.With("order", CountOrder),
        };
    }

    /// <summary>分类法的显示名。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <returns>显示名。</returns>
    public static string Label(TaxonomyDefinition taxonomy)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        return string.IsNullOrEmpty(taxonomy.Label) ? taxonomy.Name : taxonomy.Label;
    }

    /// <summary>把保存失败的原因拼进地址（动作端点回跳时用 <c>|</c> 分隔）。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>查询串里的值。</returns>
    public static string Pack(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return string.Join('|', messages.Where(static m => !string.IsNullOrWhiteSpace(m)));
    }

    private static IReadOnlyList<string> Errors(ListQuery query) =>
        query.Text("error") is { } packed ? [.. packed.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [];

    private async Task<IReadOnlyList<NpOption>> ParentsAsync(TaxonomyDefinition taxonomy, Term? editing, CancellationToken cancellationToken)
    {
        var all = await terms.QueryAsync(
            new TermQuery { Taxonomy = taxonomy.Name, PageSize = TermQuery.MaxPageSize, Order = TermOrder.Name },
            cancellationToken);

        var excluded = new HashSet<long>();
        if (editing is not null)
        {
            // 不能选自己或自己的后代（会成环）
            excluded.Add(editing.Id);
            foreach (var descendant in await terms.DescendantsAsync(editing.Id, cancellationToken))
            {
                excluded.Add(descendant.Id);
            }
        }

        var options = new List<NpOption> { new("", "无") };
        foreach (var (term, depth) in Arrange(all.Items, hierarchical: true))
        {
            if (!excluded.Contains(term.Id))
            {
                options.Add(new NpOption(term.Id.ToString(CultureInfo.InvariantCulture), string.Concat(Enumerable.Repeat("— ", depth)) + term.Name));
            }
        }

        return options;
    }

    private static List<TermFormField> BuildFields(TaxonomyDefinition taxonomy, Term? editing)
    {
        var fields = new List<TermFormField>(taxonomy.Fields.Count);
        foreach (var field in taxonomy.Fields)
        {
            var value = editing is not null && editing.Fields.TryGetValue(field.Name, out var raw) ? raw : (JsonElement?)null;
            var options = new List<NpOption>();
            if (field.Type == FieldTypes.Select && field.Setting("options") is { ValueKind: JsonValueKind.Array } list)
            {
                if (!field.Required)
                {
                    options.Add(new NpOption("", "无"));
                }

                foreach (var option in list.EnumerateArray())
                {
                    if (option.ValueKind == JsonValueKind.String && option.GetString() is { } text)
                    {
                        options.Add(new NpOption(text, text));
                    }
                }
            }

            fields.Add(new TermFormField(field, "field." + field.Name, Format(value), value?.ValueKind == JsonValueKind.True, options));
        }

        return fields;
    }

    private static string? Format(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.String => value.Value.GetString(),
        JsonValueKind.Number => value.Value.GetRawText(),
        null or JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False => null,
        _ => value.Value.GetRawText(),
    };

    /// <summary>分层分类法按父子关系排并给出缩进深度；父术语不在本页（分页截断）的按顶层算。</summary>
    private static List<(Term Term, int Depth)> Arrange(IReadOnlyList<Term> items, bool hierarchical)
    {
        if (!hierarchical)
        {
            return [.. items.Select(static t => (t, 0))];
        }

        var present = items.Select(static t => t.Id).ToHashSet();
        var byParent = items
            .GroupBy(t => t.ParentId is { } parent && present.Contains(parent) ? parent : 0L)
            .ToDictionary(static g => g.Key, static g => g.OrderBy(static t => t.Name, StringComparer.Ordinal).ToList());

        var result = new List<(Term Term, int Depth)>(items.Count);
        var seen = new HashSet<long>();
        var stack = new Stack<(Term Term, int Depth)>();
        foreach (var root in Enumerable.Reverse(byParent.GetValueOrDefault(0L, [])))
        {
            stack.Push((root, 0));
        }

        while (stack.Count > 0)
        {
            var (term, depth) = stack.Pop();
            if (!seen.Add(term.Id))
            {
                continue;
            }

            result.Add((term, depth));
            foreach (var child in Enumerable.Reverse(byParent.GetValueOrDefault(term.Id, [])))
            {
                stack.Push((child, depth + 1));
            }
        }

        // 成环之类走不到的兜底排在最后
        foreach (var term in items)
        {
            if (seen.Add(term.Id))
            {
                result.Add((term, 0));
            }
        }

        return result;
    }
}
