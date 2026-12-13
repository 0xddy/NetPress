using System.Globalization;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Routing;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>术语表格的一行。</summary>
/// <param name="Term">术语。</param>
/// <param name="Depth">层级深度（分层分类法按父子缩进）。</param>
/// <param name="EditUrl">编辑这条的地址。</param>
/// <param name="CountUrl">数量列的地址（内容列表按这个术语筛选）；没有可挂的内容类型为 <see langword="null"/>。</param>
/// <param name="ViewUrl">前台归档地址；分类法不公开为 <see langword="null"/>。</param>
/// <param name="IsDefault">是分类法的默认术语（没有勾选框、不能删，同 WordPress 的默认分类）。</param>
public sealed record TermListRow(Term Term, int Depth, string EditUrl, string? CountUrl, string? ViewUrl, bool IsDefault = false);

/// <summary>术语表格的一列（名称列总在，不在这里）。</summary>
/// <param name="Id">列 ID（显示选项里开关用）：<c>description</c> / <c>slug</c> / <c>posts</c>。</param>
/// <param name="Label">列名。</param>
/// <param name="SortUrl">点表头排序的地址。</param>
/// <param name="Sorted">按这一列排序时的方向（<c>asc</c> / <c>desc</c>）；没按它排为 <see langword="null"/>。</param>
public sealed record TermListColumn(string Id, string Label, string SortUrl, string? Sorted);

/// <summary>术语页（照 WordPress edit-tags.php）的数据：左栏新建表单 / 编辑态，右栏列表。</summary>
public sealed record TermListModel
{
    /// <summary>分类法。</summary>
    public required TaxonomyDefinition Taxonomy { get; init; }

    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>页头标题（分类法的显示名）。</summary>
    public required string Title { get; init; }

    /// <summary>正在编辑的术语；新建为 <see langword="null"/>。</summary>
    public Term? Editing { get; init; }

    /// <summary>父术语下拉的候选（只有分层分类法；已去掉自己与后代）。</summary>
    public required IReadOnlyList<NpOption> Parents { get; init; }

    /// <summary>上一次保存没通过的逐字段原因（字段名 → 一句话）。</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>上一次保存没通过的原因。</summary>
    public required IReadOnlyList<string> Errors { get; init; }

    /// <summary>表格的行。</summary>
    public required IReadOnlyList<TermListRow> Rows { get; init; }

    /// <summary>当前页。</summary>
    public required TermPage Page { get; init; }

    /// <summary>名称列的排序地址。</summary>
    public required string NameSortUrl { get; init; }

    /// <summary>按名称排序时的方向；没按名称排为 <see langword="null"/>。</summary>
    public string? NameSorted { get; init; }

    /// <summary>名称以外的列（描述、别名、总数），全部（显示选项里隐藏的由页面去掉）。</summary>
    public required IReadOnlyList<TermListColumn> Columns { get; init; }

    /// <summary>分类法的默认术语（表格下面的说明里写它的名字）；没有为 <see langword="null"/>。</summary>
    public Term? Default { get; init; }

    /// <summary>数量列点进去的内容类型（说明里的「文章」）；没有为 <see langword="null"/>。</summary>
    public ContentTypeDefinition? CountType { get; init; }

    /// <summary>是否在搜索。</summary>
    public bool IsFiltered => Query.Search is not null;
}

/// <summary>
/// 组装术语页（照 WordPress edit-tags.php）：排序（名称 / 描述 / 别名 / 总数，正倒序）、缺省排序时分层缩进、数量列的筛选地址、默认术语，
/// 以及左栏表单的父术语候选。请求作用域。
/// </summary>
public sealed class TermListService(ITermStore terms, IContentTypeRegistry types, IPermalinkRouter permalinks, IStringLocalizer translator, IStringLocalizerFactory localizers)
{
    /// <summary>可排序的列：查询串 <c>order</c> 的值（倒序前面加 <c>-</c>）。</summary>
    private static readonly string[] SortKeys = ["name", "description", "slug", "count"];

    /// <summary>组装。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<TermListModel> LoadAsync(TaxonomyDefinition taxonomy, ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(query);

        // 排序：缺省按名称正序并分层缩进（WordPress 没带 orderby 时才按层级排）；点了表头就是平铺的
        var (sortKey, descending) = ParseOrder(query.Order);
        var order = (sortKey, descending) switch
        {
            ("count", true) => TermOrder.CountDescending,
            ("count", false) => TermOrder.Count,
            ("slug", true) => TermOrder.SlugDescending,
            ("slug", false) => TermOrder.Slug,
            ("description", true) => TermOrder.DescriptionDescending,
            ("description", false) => TermOrder.Description,
            ("name", true) => TermOrder.NameDescending,
            _ => TermOrder.Name,
        };
        var hierarchical = taxonomy.Hierarchical && sortKey is null && query.Search is null;

        // 默认术语先取（站点里还没有就在这里建出来，列表里随即有它）
        var fallback = taxonomy.DefaultTerm is null ? null : await terms.DefaultAsync(taxonomy.Name, cancellationToken);
        var page = await terms.QueryAsync(
            new TermQuery
            {
                Taxonomy = taxonomy.Name,
                Search = query.Search,
                Page = query.Page,
                PageSize = query.PageSize,
                Order = order,
            },
            cancellationToken);

        // 数量列点进哪个内容类型的列表：菜单带来的 type，否则这个分类法挂的第一个类型
        var attached = types.All.Where(t => t.ShowInAdmin && taxonomy.AppliesTo(t)).ToList();
        var fromType = query.Text("type") is { } name ? attached.FirstOrDefault(t => t.Name == name) : null;
        var countType = fromType ?? attached.FirstOrDefault();

        var rows = new List<TermListRow>(page.Items.Count);
        foreach (var (term, depth) in Arrange(page.Items, hierarchical))
        {
            rows.Add(new TermListRow(
                term,
                depth,
                query.With("edit", term.Id.ToString(CultureInfo.InvariantCulture), resetPage: false),
                countType is null ? null : AdminPaths.ContentList(countType.Name) + "?term." + taxonomy.Name + "=" + Uri.EscapeDataString(term.Slug),
                taxonomy.IsPublic ? permalinks.TermArchiveFor(taxonomy.Name, term.Slug) : null,
                term.Id == fallback?.Id));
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
            Title = localizers.Create(taxonomy.PluginId, string.Empty)[Label(taxonomy)].Value,
            Editing = editing,
            Parents = taxonomy.Hierarchical ? await ParentsAsync(taxonomy, editing, cancellationToken) : [],
            Errors = Errors(query),
            Rows = rows,
            Page = page,
            NameSortUrl = SortUrl(query, "name", sortKey ?? "name", descending),
            NameSorted = Sorted("name", sortKey ?? "name", descending),
            Columns =
            [
                new TermListColumn("description", translator["MenuEditor.Description"].Value, SortUrl(query, "description", sortKey, descending), Sorted("description", sortKey, descending)),
                new TermListColumn("slug", translator["Rows.Slug"].Value, SortUrl(query, "slug", sortKey, descending), Sorted("slug", sortKey, descending)),
                new TermListColumn("posts", translator["TermList.Total"].Value, SortUrl(query, "count", sortKey, descending), Sorted("count", sortKey, descending)),
            ],
            Default = fallback,
            CountType = countType,
        };
    }

    /// <summary>渲染与提交使用同一组术语字段。</summary>
    internal static async ValueTask<IReadOnlyList<FieldDefinition>> FormFieldsAsync(
        IHooks hooks, TaxonomyDefinition taxonomy, bool creating, CancellationToken cancellationToken)
    {
        var fields = await hooks.ApplyAsync(TermHooks.AdminFields, taxonomy.Fields, taxonomy, cancellationToken);
        return creating ? hooks.Apply(TermHooks.AdminCreateFields, fields, taxonomy) : fields;
    }

    /// <summary>分类法的显示名（页面标题、菜单、框标题）。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <returns>显示名。</returns>
    public static string Label(TaxonomyDefinition taxonomy)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        return string.IsNullOrEmpty(taxonomy.Label) ? taxonomy.Name : taxonomy.Label;
    }

    /// <summary>短语里用的名词：「添加分类」「所有分类」「搜索分类」里的「分类」。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <returns>名词。</returns>
    public static string Item(TaxonomyDefinition taxonomy)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        return string.IsNullOrEmpty(taxonomy.ItemLabel) ? Label(taxonomy) : taxonomy.ItemLabel;
    }

    /// <summary>把保存失败的原因拼进地址（动作端点回跳时用 <c>|</c> 分隔）。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>查询串里的值。</returns>
    public static string Pack(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return string.Join('|', messages.Where(static m => !string.IsNullOrWhiteSpace(m)));
    }

    /// <summary>父术语下拉的选项（照 WordPress wp_dropdown_categories：每深一层前面三个不换行空格）。编辑页的快速添加也用它。</summary>
    /// <param name="items">分类法的全部术语。</param>
    /// <returns>值（术语 ID）、文字、深度。</returns>
    public static IReadOnlyList<(string Value, string Label, int Depth)> DropdownOptions(IReadOnlyList<Term> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return [.. Arrange(items, hierarchical: true).Select(static x => (x.Term.Id.ToString(CultureInfo.InvariantCulture), string.Concat(Enumerable.Repeat("   ", x.Depth)) + x.Term.Name, x.Depth))];
    }

    /// <summary>分层分类法按父子关系排并给出深度；父术语不在这一批里（分页截断、被筛掉）的按顶层算。编辑页的分类树也用它。</summary>
    /// <param name="items">术语。</param>
    /// <param name="hierarchical">是否分层。</param>
    /// <returns>术语与深度。</returns>
    internal static List<(Term Term, int Depth)> Arrange(IReadOnlyList<Term> items, bool hierarchical)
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

    private static (string? Key, bool Descending) ParseOrder(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return (null, false);
        }

        var descending = raw.StartsWith('-');
        var key = descending ? raw[1..] : raw;
        return SortKeys.Contains(key, StringComparer.Ordinal) ? (key, descending) : (null, false);
    }

    /// <summary>表头的排序地址：正在按这一列排就反过来，否则从正序开始（同 WordPress 术语表的列）。</summary>
    private static string SortUrl(ListQuery query, string key, string? currentKey, bool descending)
    {
        var nextDescending = key == currentKey && !descending;
        return query.With("order", (nextDescending ? "-" : "") + key);
    }

    private static string? Sorted(string key, string? currentKey, bool descending) => key == currentKey ? (descending ? "desc" : "asc") : null;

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

        // 同 WordPress 的父级下拉：「无」+ 按层级、每深一层三个不换行空格
        var options = new List<NpOption> { new("", translator["ColorControl.None"].Value) };
        foreach (var (value, label, _) in DropdownOptions(all.Items))
        {
            if (!excluded.Contains(long.Parse(value, CultureInfo.InvariantCulture)))
            {
                options.Add(new NpOption(value, label));
            }
        }

        return options;
    }
}
