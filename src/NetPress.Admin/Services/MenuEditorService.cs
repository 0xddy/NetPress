using System.Globalization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Menus;
using NetPress.Themes;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>菜单项能往哪个方向挪（35 P09，没有拖拽时的四个按钮）。</summary>
public enum MenuItemMove
{
    /// <summary>和上一个兄弟换位。</summary>
    Up,

    /// <summary>和下一个兄弟换位。</summary>
    Down,

    /// <summary>升一级：挪到父项后面。</summary>
    Promote,

    /// <summary>降一级：成为上一个兄弟的最后一个子项。</summary>
    Demote,
}

/// <summary>改完菜单项树的结果：改好的树，或一句改不动的原因。</summary>
/// <param name="Items">新的菜单项树；没改动为 <see langword="null"/>。</param>
/// <param name="Error">改不动的原因；成功为 <see langword="null"/>。</param>
public sealed record MenuTreeEdit(IReadOnlyList<MenuItemDraft>? Items, string? Error);

/// <summary>「显示位置」里的一行。</summary>
/// <param name="Key">位置名。</param>
/// <param name="Label">显示名；主题没声明时就是位置名。</param>
/// <param name="Declared">当前主题是否声明了它。</param>
/// <param name="Checked">这个菜单是否挂在上面。</param>
/// <param name="TakenBy">被别的菜单占着时它的名字；没被占为 <see langword="null"/>。</param>
public sealed record MenuLocationRow(string Key, string Label, bool Declared, bool Checked, string? TakenBy);

/// <summary>菜单项树里的一行。</summary>
/// <param name="Item">菜单项。</param>
/// <param name="Label">显示标签（内容 / 术语项留空时用目标标题）。</param>
/// <param name="Target">目标或地址的说明。</param>
/// <param name="Mono">目标是否按等宽显示（自定义链接的地址）。</param>
/// <param name="Kind">种类徽标的文字。</param>
/// <param name="Outline">种类徽标是否用描边（分组标题）。</param>
/// <param name="Missing">目标已经不在了。</param>
/// <param name="Open">这一行是否展开成编辑表单。</param>
/// <param name="ToggleUrl">展开 / 收起的地址。</param>
/// <param name="CanMoveUp">能不能上移。</param>
/// <param name="CanMoveDown">能不能下移。</param>
/// <param name="CanPromote">能不能升一级。</param>
/// <param name="CanDemote">能不能降一级。</param>
/// <param name="Children">子项。</param>
public sealed record MenuItemRow(
    MenuItem Item,
    string Label,
    string Target,
    bool Mono,
    string Kind,
    bool Outline,
    bool Missing,
    bool Open,
    string ToggleUrl,
    bool CanMoveUp,
    bool CanMoveDown,
    bool CanPromote,
    bool CanDemote,
    IReadOnlyList<MenuItemRow> Children);

/// <summary>「添加项」面板里的一个候选。</summary>
/// <param name="Id">内容或术语 ID。</param>
/// <param name="Label">标题或名称。</param>
/// <param name="Note">附注（未发布的状态）；没有为 <see langword="null"/>。</param>
public sealed record MenuCandidate(long Id, string Label, string? Note);

/// <summary>菜单页（35 P09）的数据。</summary>
public sealed record MenuEditorModel
{
    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>菜单下拉的选项（标明项数与位置）。</summary>
    public required IReadOnlyList<NpOption> Choices { get; init; }

    /// <summary>正在编辑的菜单；一个都没有为 <see langword="null"/>。</summary>
    public Menu? Menu { get; init; }

    /// <summary>菜单项树。</summary>
    public IReadOnlyList<MenuItemRow> Items { get; init; } = [];

    /// <summary>显示位置。</summary>
    public IReadOnlyList<MenuLocationRow> Locations { get; init; } = [];

    /// <summary>上一次保存没通过的原因。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>是否在新建菜单（<c>?new=1</c>）。</summary>
    public bool Creating { get; init; }

    /// <summary>默认展开的「添加项」面板：<c>content</c> / <c>term</c> / <c>url</c>。</summary>
    public string? AddPanel { get; init; }

    /// <summary>内容类型下拉。</summary>
    public IReadOnlyList<NpOption> Types { get; init; } = [];

    /// <summary>选中的内容类型。</summary>
    public string? Type { get; init; }

    /// <summary>内容候选。</summary>
    public IReadOnlyList<MenuCandidate> Contents { get; init; } = [];

    /// <summary>分类法下拉。</summary>
    public IReadOnlyList<NpOption> Taxonomies { get; init; } = [];

    /// <summary>选中的分类法。</summary>
    public string? Taxonomy { get; init; }

    /// <summary>术语候选。</summary>
    public IReadOnlyList<MenuCandidate> Terms { get; init; } = [];

    /// <summary>这一页的地址（动作做完回到这里）。</summary>
    public required string SelfUrl { get; init; }

    /// <summary>关掉新建对话框的地址。</summary>
    public required string CloseUrl { get; init; }
}

/// <summary>
/// 组装菜单页（35 P09）：菜单下拉、菜单项树（标签与目标已解析）、主题声明的位置、「添加项」三个面板的候选；
/// 另外提供菜单项树的四种挪动、删除、改标签与追加（动作端点用）。请求作用域。
/// </summary>
public sealed class MenuEditorService(
    IMenuStore menus,
    IContentStore contents,
    ITermStore terms,
    IContentTypeRegistry types,
    ITaxonomyRegistry taxonomies,
    IThemeCatalog themes,
    AdminContext admin)
{
    /// <summary>「添加项」面板一次列多少候选。</summary>
    private const int CandidateCount = 20;

    /// <summary>组装。</summary>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<MenuEditorModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var all = await menus.AllAsync(cancellationToken);
        var current = query.Number("menu") is { } id and > 0 ? all.FirstOrDefault(m => m.Id == id) : null;
        current ??= all.Count > 0 ? all[0] : null;

        var adminTypes = types.All.Where(static t => t.ShowInAdmin).ToList();
        var allTaxonomies = taxonomies.All;
        var type = query.Text("type") is { } typeName && adminTypes.Any(t => t.Name == typeName) ? typeName : adminTypes.Count > 0 ? adminTypes[0].Name : null;
        var taxonomy = query.Text("taxonomy") is { } taxonomyName && taxonomies.Find(taxonomyName) is not null
            ? taxonomyName
            : allTaxonomies.Count > 0 ? allTaxonomies[0].Name : null;

        return new MenuEditorModel
        {
            Query = query,
            Choices = [.. all.Select(m => new NpOption(Str(m.Id), Describe(m)))],
            Menu = current,
            Items = current is null ? [] : await RowsAsync(current, query, cancellationToken),
            Locations = current is null ? [] : Locations(all, current),
            Errors = query.Text("error") is { } packed ? [.. packed.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [],
            // 一个菜单都没有时直接给新建对话框；「取消」带 new=0 回来，免得关了又自己弹出来
            Creating = query.Text("new") == "1" || (all.Count == 0 && query.Text("new") != "0"),
            AddPanel = query.Text("add"),
            Types = [.. adminTypes.Select(static t => new NpOption(t.Name, t.Label))],
            Type = type,
            Contents = type is null ? [] : await ContentsAsync(type, query.Text("qc"), cancellationToken),
            Taxonomies = [.. taxonomies.All.Select(static t => new NpOption(t.Name, string.IsNullOrEmpty(t.Label) ? t.Name : t.Label))],
            Taxonomy = taxonomy,
            Terms = taxonomy is null ? [] : await TermsAsync(taxonomy, query.Text("qt"), cancellationToken),
            SelfUrl = query.ToString(),
            CloseUrl = all.Count == 0 ? CloseWithoutMenus(query.Without(["new", "error"])) : query.Without(["new", "error"]),
        };
    }

    /// <summary>没有菜单时「取消」回到的地址：带上 <c>new=0</c>，页面就不再自动弹新建对话框。</summary>
    private static string CloseWithoutMenus(string url) => url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "new=0";

    /// <summary>把保存失败的原因拼进地址（与术语页同一套 <c>|</c> 分隔）。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>查询串里的值。</returns>
    public static string Pack(IReadOnlyList<string> messages) => TermListService.Pack(messages);

    /// <summary>挪一个菜单项：上移 / 下移 / 升一级 / 降一级。</summary>
    /// <param name="menu">菜单。</param>
    /// <param name="itemId">菜单项 ID。</param>
    /// <param name="move">方向。</param>
    /// <returns>改好的树，或一句改不动的原因。</returns>
    public static MenuTreeEdit Move(Menu menu, long itemId, MenuItemMove move)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var items = Mutable(menu.ToDraft().Items);
        if (Locate(items, itemId) is not { Count: > 0 } path)
        {
            return new MenuTreeEdit(null, "这一项已经不在了。");
        }

        var (list, index) = path[^1];
        switch (move)
        {
            case MenuItemMove.Up when index == 0:
                return new MenuTreeEdit(null, "已经在最上面了。");
            case MenuItemMove.Down when index == list.Count - 1:
                return new MenuTreeEdit(null, "已经在最下面了。");
            case MenuItemMove.Promote when path.Count < 2:
                return new MenuTreeEdit(null, "已经是顶层了。");
            case MenuItemMove.Demote when index == 0:
                return new MenuTreeEdit(null, "上面没有可以放进去的项。");
            case MenuItemMove.Up:
                (list[index - 1], list[index]) = (list[index], list[index - 1]);
                break;
            case MenuItemMove.Down:
                (list[index + 1], list[index]) = (list[index], list[index + 1]);
                break;
            case MenuItemMove.Promote:
                var (parentList, parentIndex) = path[^2];
                var promoted = list[index];
                list.RemoveAt(index);
                parentList.Insert(parentIndex + 1, promoted);
                break;
            default:
                var demoted = list[index];
                var target = Children(list[index - 1]);
                list.RemoveAt(index);
                target.Add(demoted);
                break;
        }

        return new MenuTreeEdit(items, null);
    }

    /// <summary>删掉一个菜单项；它的子项升一级，顶到它原来的位置。</summary>
    /// <param name="menu">菜单。</param>
    /// <param name="itemId">菜单项 ID。</param>
    /// <returns>改好的树，或一句原因。</returns>
    public static MenuTreeEdit Remove(Menu menu, long itemId)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var items = Mutable(menu.ToDraft().Items);
        if (Locate(items, itemId) is not { Count: > 0 } path)
        {
            return new MenuTreeEdit(null, "这一项已经不在了。");
        }

        var (list, index) = path[^1];
        var children = Children(list[index]);
        list.RemoveAt(index);
        list.InsertRange(index, children);
        return new MenuTreeEdit(items, null);
    }

    /// <summary>改一个菜单项的标签与地址（地址只对自定义链接有意义）。</summary>
    /// <param name="menu">菜单。</param>
    /// <param name="itemId">菜单项 ID。</param>
    /// <param name="label">标签。</param>
    /// <param name="url">地址。</param>
    /// <returns>改好的树，或一句原因。</returns>
    public static MenuTreeEdit Relabel(Menu menu, long itemId, string? label, string? url)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var items = Mutable(menu.ToDraft().Items);
        if (Locate(items, itemId) is not { Count: > 0 } path)
        {
            return new MenuTreeEdit(null, "这一项已经不在了。");
        }

        var (list, index) = path[^1];
        var item = list[index];
        list[index] = item with
        {
            Label = label?.Trim() ?? "",
            Url = item.Kind == MenuItemKinds.Url ? url?.Trim() : item.Url,
        };
        return new MenuTreeEdit(items, null);
    }

    /// <summary>往顶层末尾追加菜单项。</summary>
    /// <param name="menu">菜单。</param>
    /// <param name="added">要加的项。</param>
    /// <returns>改好的树。</returns>
    public static MenuTreeEdit Append(Menu menu, IReadOnlyList<MenuItemDraft> added)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(added);
        if (added.Count == 0)
        {
            return new MenuTreeEdit(null, "没有选中任何项。");
        }

        var items = Mutable(menu.ToDraft().Items);
        items.AddRange(added);
        return new MenuTreeEdit(items, null);
    }

    private static string Str(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static List<MenuItemDraft> Mutable(IReadOnlyList<MenuItemDraft> items) =>
        [.. items.Select(static i => i with { Children = Mutable(i.Children) })];

    private static List<MenuItemDraft> Children(MenuItemDraft item) => (List<MenuItemDraft>)item.Children;

    /// <summary>找一项：从顶层到它自己的 (所在列表, 下标) 路径；没找到为 <see langword="null"/>。</summary>
    private static List<(List<MenuItemDraft> List, int Index)>? Locate(List<MenuItemDraft> items, long itemId)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Id == itemId)
            {
                return [(items, i)];
            }

            if (Locate(Children(items[i]), itemId) is { } deeper)
            {
                deeper.Insert(0, (items, i));
                return deeper;
            }
        }

        return null;
    }

    private static string Describe(Menu menu)
    {
        var suffix = menu.Locations.Count > 0 ? " · " + string.Join("、", menu.Locations) : " · 未分配";
        return menu.Name + "（" + menu.Items.Count.ToString(CultureInfo.CurrentCulture) + " 项）" + suffix;
    }

    private List<MenuLocationRow> Locations(IReadOnlyList<Menu> all, Menu current)
    {
        var declared = admin.Descriptor.Theme is { } theme && themes.Find(theme) is { } manifest
            ? manifest.Menus
            : new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new Dictionary<string, Menu>(StringComparer.Ordinal);
        foreach (var menu in all)
        {
            foreach (var location in menu.Locations)
            {
                taken.TryAdd(location, menu);
            }
        }

        var rows = new List<MenuLocationRow>();
        foreach (var (key, label) in declared)
        {
            rows.Add(Row(key, string.IsNullOrWhiteSpace(label) ? key : label, declared: true));
        }

        // 换了主题后仍被占着的旧位置也要列出来，否则一保存就悄悄丢了
        foreach (var key in taken.Keys.Where(k => !declared.ContainsKey(k)).OrderBy(static k => k, StringComparer.Ordinal))
        {
            rows.Add(Row(key, key, declared: false));
        }

        return rows;

        MenuLocationRow Row(string key, string label, bool declared)
        {
            var owner = taken.GetValueOrDefault(key);
            return new MenuLocationRow(key, label, declared, owner?.Id == current.Id, owner is null || owner.Id == current.Id ? null : owner.Name);
        }
    }

    private async Task<List<MenuCandidate>> ContentsAsync(string type, string? search, CancellationToken cancellationToken)
    {
        var page = await contents.QueryAsync(
            new ContentQuery
            {
                Types = [type],
                Search = search,
                PageSize = CandidateCount,
                Order = ContentOrder.TitleAscending,
                NoCache = true,
            },
            cancellationToken);
        return [.. page.Items.Select(static c => new MenuCandidate(
            c.Id,
            c.Title.Length > 0 ? c.Title : "（无标题）",
            ContentListService.DescribeStatus(c.Status)?.Label))];
    }

    private async Task<List<MenuCandidate>> TermsAsync(string taxonomy, string? search, CancellationToken cancellationToken)
    {
        var page = await terms.QueryAsync(
            new TermQuery { Taxonomy = taxonomy, Search = search, PageSize = CandidateCount, Order = TermOrder.Name },
            cancellationToken);
        return [.. page.Items.Select(static t => new MenuCandidate(t.Id, t.Name, null))];
    }

    private async Task<List<MenuItemRow>> RowsAsync(Menu menu, ListQuery query, CancellationToken cancellationToken)
    {
        var open = query.Number("item");
        var contentIds = menu.Items.Where(static i => i.Kind == MenuItemKinds.Content && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
        var termIds = menu.Items.Where(static i => i.Kind == MenuItemKinds.Term && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
        var byContent = new Dictionary<long, Content>();
        if (contentIds.Count > 0)
        {
            var found = await contents.QueryAsync(new ContentQuery { Ids = contentIds, PageSize = Math.Min(contentIds.Count, ContentQuery.MaxPageSize), NoCache = true }, cancellationToken);
            byContent = found.Items.ToDictionary(static c => c.Id);
        }

        var byTerm = new Dictionary<long, Term>();
        if (termIds.Count > 0)
        {
            var found = await terms.QueryAsync(new TermQuery { Ids = termIds, PageSize = Math.Min(termIds.Count, TermQuery.MaxPageSize) }, cancellationToken);
            byTerm = found.Items.ToDictionary(static t => t.Id);
        }

        var byParent = menu.Items.ToLookup(static i => i.ParentId);
        return Build(null, 0);

        List<MenuItemRow> Build(long? parentId, int depth)
        {
            var siblings = byParent[parentId].OrderBy(static i => i.SortOrder).ThenBy(static i => i.Id).ToList();
            var rows = new List<MenuItemRow>(siblings.Count);
            for (var i = 0; i < siblings.Count; i++)
            {
                var item = siblings[i];
                var expanded = open == item.Id;
                rows.Add(new MenuItemRow(
                    item,
                    Label(item),
                    Target(item),
                    item.Kind == MenuItemKinds.Url,
                    Kind(item),
                    item.Kind == MenuItemKinds.Custom,
                    Missing(item),
                    expanded,
                    expanded ? query.Without(["item", "error"]) : query.With("item", Str(item.Id), resetPage: false),
                    i > 0,
                    i < siblings.Count - 1,
                    depth > 0,
                    i > 0,
                    Build(item.Id, depth + 1)));
            }

            return rows;
        }

        bool Missing(MenuItem item) => item.Kind switch
        {
            MenuItemKinds.Content => item.TargetId is not { } id || !byContent.ContainsKey(id),
            MenuItemKinds.Term => item.TargetId is not { } id || !byTerm.ContainsKey(id),
            _ => false,
        };

        string Label(MenuItem item)
        {
            if (item.Label.Length > 0)
            {
                return item.Label;
            }

            return item.Kind switch
            {
                MenuItemKinds.Content when item.TargetId is { } id && byContent.TryGetValue(id, out var content) && content.Title.Length > 0 => content.Title,
                MenuItemKinds.Term when item.TargetId is { } id && byTerm.TryGetValue(id, out var term) => term.Name,
                _ => "（未命名）",
            };
        }

        string Target(MenuItem item) => item.Kind switch
        {
            MenuItemKinds.Content when item.TargetId is { } id && byContent.TryGetValue(id, out var content) =>
                content.Title.Length > 0 ? content.Title : "（无标题）",
            MenuItemKinds.Term when item.TargetId is { } id && byTerm.TryGetValue(id, out var term) => term.Name,
            MenuItemKinds.Content or MenuItemKinds.Term => "目标已经不在了",
            MenuItemKinds.Url => item.Url ?? "",
            _ => "不链接",
        };

        string Kind(MenuItem item) => item.Kind switch
        {
            MenuItemKinds.Content when item.TargetId is { } id && byContent.TryGetValue(id, out var content) && types.Find(content.Type) is { } definition => definition.Label,
            MenuItemKinds.Content => "内容",
            MenuItemKinds.Term when item.TargetId is { } id && byTerm.TryGetValue(id, out var term) && taxonomies.Find(term.Taxonomy) is { Label.Length: > 0 } definition => definition.Label,
            MenuItemKinds.Term => "术语",
            MenuItemKinds.Url => "自定义链接",
            _ => "分组标题",
        };
    }
}
