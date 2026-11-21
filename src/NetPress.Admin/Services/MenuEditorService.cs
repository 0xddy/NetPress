using System.Globalization;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Themes;
using NetPress.Localization;
using NetPress.Menus;
using NetPress.Themes;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>
/// 菜单项的挪法（照 WordPress nav-menu.js 的 <c>moveMenuItem</c>：菜单项是一张按先序排好的扁平表，每项带深度）。
/// </summary>
public enum MenuItemMove
{
    /// <summary>「上一位」：连同子项挪到前一项前面；前一项是子项时跟着变成同一层。</summary>
    Up,

    /// <summary>「下一位」：挪到后一项（连同它的子项）后面；后一项有子项时成为它的第一个子项。</summary>
    Down,

    /// <summary>「最顶」：连同子项挪到最前面（只对顶层项）。</summary>
    Top,

    /// <summary>「X 之外」：连同子项升一级，位置不动。</summary>
    Left,

    /// <summary>「X 下」：连同子项降一级，成为前一个同级项的子项，位置不动。</summary>
    Right,
}

/// <summary>改完菜单项树的结果：改好的树，或一句改不动的原因。</summary>
/// <param name="Items">新的菜单项树；没改动为 <see langword="null"/>。</param>
/// <param name="Error">改不动的原因；成功为 <see langword="null"/>。</param>
public sealed record MenuTreeEdit(IReadOnlyList<MenuItemDraft>? Items, string? Error);

/// <summary>「菜单位置」里的一行。</summary>
/// <param name="Key">位置名。</param>
/// <param name="Label">显示名；主题没声明时就是位置名。</param>
/// <param name="Declared">当前主题是否声明了它。</param>
/// <param name="Checked">这个菜单是否挂在上面。</param>
/// <param name="TakenBy">被别的菜单占着时它的名字；没被占为 <see langword="null"/>。</param>
public sealed record MenuLocationRow(string Key, string Label, bool Declared, bool Checked, string? TakenBy);

/// <summary>「管理位置」表格里的一行（WordPress nav-menus.php?action=locations 的 <c>tr.menu-locations-row</c>）。</summary>
/// <param name="Key">位置名。</param>
/// <param name="Label">显示名（主题链合并后的；没写显示名时就是位置名）。</param>
/// <param name="MenuId">现在挂着的菜单；没挂为 <see langword="null"/>。</param>
public sealed record MenuAssignmentRow(string Key, string Label, long? MenuId);

/// <summary>「移动至」里这一项能用的挪法（照 WordPress 的 <c>refreshAdvancedAccessibilityOfItem</c>）。</summary>
/// <param name="Shown">整组是否显示（菜单里不止一项）。</param>
/// <param name="Up">「上一位」。</param>
/// <param name="Down">「下一位」。</param>
/// <param name="Top">「最顶」。</param>
/// <param name="OutFrom">「X 之外」的 X（父项名）；不能升级为 <see langword="null"/>。</param>
/// <param name="Under">「X 下」的 X（前一个同级项名）；不能降级为 <see langword="null"/>。</param>
public sealed record MenuItemMoves(bool Shown, bool Up, bool Down, bool Top, string? OutFrom, string? Under);

/// <summary>菜单项扁平表里的一行（按先序；<see cref="Depth"/> 表示层级，子项紧跟在父项后面）。</summary>
public sealed record MenuItemRow
{
    /// <summary>表单里的键：已有项是它的 ID，刚加进来还没保存的是 <c>n1</c>、<c>n2</c>……</summary>
    public required string Key { get; init; }

    /// <summary>菜单项；还没保存的为 <see langword="null"/>。</summary>
    public MenuItem? Item { get; init; }

    /// <summary>种类，见 <see cref="MenuItemKinds"/>。</summary>
    public required string Kind { get; init; }

    /// <summary>目标：内容 ID 或术语 ID。</summary>
    public long? TargetId { get; init; }

    /// <summary>条上显示的标签（内容 / 术语项留空时用目标标题）。</summary>
    public required string Label { get; init; }

    /// <summary>「导航标签」框里的值（存着的标签，可能为空）。</summary>
    public required string Value { get; init; }

    /// <summary>地址（自定义链接）。</summary>
    public string? Url { get; init; }

    /// <summary>「导航标签」留空时的占位（目标标题）；自定义链接没有。</summary>
    public string? Placeholder { get; init; }

    /// <summary>「title 属性」框里的值。</summary>
    public string TitleAttribute { get; init; } = "";

    /// <summary>「在新标签页中打开链接」是否勾上。</summary>
    public bool OpenInNewTab { get; init; }

    /// <summary>「CSS 类（可选）」框里的值。</summary>
    public string CssClasses { get; init; } = "";

    /// <summary>「链接关系（XFN）」框里的值。</summary>
    public string Rel { get; init; } = "";

    /// <summary>「描述」框里的值。</summary>
    public string Description { get; init; } = "";

    /// <summary>目标或地址的说明（「原始：」后面那段）。</summary>
    public required string Target { get; init; }

    /// <summary>目标是否按等宽显示。</summary>
    public bool Mono { get; init; }

    /// <summary>种类徽标的文字。</summary>
    public required string KindLabel { get; init; }

    /// <summary>目标已经不在了。</summary>
    public bool Missing { get; init; }

    /// <summary>深度（顶层 0）。</summary>
    public int Depth { get; init; }

    /// <summary>这一行是否展开着设置（地址里的 <c>item</c>）。</summary>
    public bool Open { get; init; }

    /// <summary>展开 / 收起的地址（没有脚本时用）。</summary>
    public required string ToggleUrl { get; init; }

    /// <summary>「移动至」能用的挪法。</summary>
    public required MenuItemMoves Moves { get; init; }

    /// <summary>是否刚加进来、还没保存（WordPress 的 <c>pending</c>）。</summary>
    public bool Pending => Item is null;
}

/// <summary>「添加菜单项」面板里的一个候选。</summary>
/// <param name="Id">内容或术语 ID。</param>
/// <param name="Label">标题或名称。</param>
/// <param name="Note">附注（未发布的状态）；没有为 <see langword="null"/>。</param>
public sealed record MenuCandidate(long Id, string Label, string? Note);

/// <summary>扁平表里的一项：键与深度（挪动只改这两样）。</summary>
/// <param name="Key">表单键。</param>
/// <param name="Depth">深度。</param>
public sealed record MenuFlatItem(string Key, int Depth);

/// <summary>菜单页（35 P09）的数据。</summary>
public sealed record MenuEditorModel
{
    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>菜单下拉的选项。</summary>
    public required IReadOnlyList<NpOption> Choices { get; init; }

    /// <summary>正在编辑的菜单；一个都没有为 <see langword="null"/>。</summary>
    public Menu? Menu { get; init; }

    /// <summary>菜单项（扁平、按先序）。</summary>
    public IReadOnlyList<MenuItemRow> Items { get; init; } = [];

    /// <summary>菜单位置。</summary>
    public IReadOnlyList<MenuLocationRow> Locations { get; init; } = [];

    /// <summary>上一次保存没通过的原因。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>是否在新建菜单（<c>?new=1</c>）。</summary>
    public bool Creating { get; init; }

    /// <summary>默认展开的「添加菜单项」面板：<c>content</c> / <c>term</c> / <c>url</c>。</summary>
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

    /// <summary>关掉新建的地址。</summary>
    public required string CloseUrl { get; init; }

    /// <summary>是否在「管理位置」页签（<c>?action=locations</c>）。</summary>
    public bool LocationsTab { get; init; }

    /// <summary>主题声明了位置且已有菜单，或已经进入位置管理时，显示「管理位置」页签。</summary>
    public bool ShowLocationsTab { get; init; }

    /// <summary>「管理位置」的表格：主题链声明的位置（顺序同前台），各自挂着的菜单。没有声明的位置为空。</summary>
    public IReadOnlyList<MenuAssignmentRow> Assignments { get; init; } = [];

    /// <summary>「管理位置」下拉里的菜单（按名字；名字超过 40 个字截断加「…」，同 <c>wp_html_excerpt</c>）。</summary>
    public IReadOnlyList<NpOption> MenuOptions { get; init; } = [];

    /// <summary>「使用新菜单」带来的位置（<c>use-location</c>，只认主题链声明过的）：新建表单带上它，建好就挂上。</summary>
    public string? UseLocation { get; init; }
}

/// <summary>
/// 组装菜单页（35 P09）：菜单下拉、菜单项扁平表（标签与目标已解析、每项能用的挪法）、主题声明的位置、「添加菜单项」三个面板的候选；
/// 另外提供照 WordPress nav-menu.js 的扁平表挪动 / 移除 / 还原成树（动作端点与「保存菜单」用）。请求作用域。
/// </summary>
public sealed class MenuEditorService(
    IMenuStore menus,
    IContentStore contents,
    ITermStore terms,
    IContentTypeRegistry types,
    ITaxonomyRegistry taxonomies,
    IThemeCatalog themes,
    AdminContext admin,
    IStringLocalizer translator)
{
    /// <summary>WordPress 的 <c>globalMaxDepth</c>：最深 11 层。</summary>
    public const int MaxDepth = 11;

    /// <summary>「添加菜单项」面板一次列多少候选。</summary>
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

        // 「管理位置」页签：只列主题链声明的位置；编辑页签那一大堆（菜单项、候选）就不用查了
        var locationsTab = query.Text("action") == "locations";
        var declared = DeclaredLocations();
        // 一个菜单都没有时直接给新建；「取消」带 new=0 回来，免得关了又自己弹出来
        var creating = query.Text("new") == "1" || (all.Count == 0 && query.Text("new") != "0");
        if (query.Text("use-location") is { } use && (!creating || !declared.ContainsKey(use)))
        {
            // 「使用新菜单」的位置只给新建表单用：别的情况（或不认识的位置）从地址里拿掉，免得被链接、GET 表单、returnUrl 带走
            query = ListQuery.Parse(query.Without(["use-location"]));
        }

        var assigned = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var menu in all)
        {
            foreach (var location in menu.Locations)
            {
                assigned.TryAdd(location, menu.Id);
            }
        }

        return new MenuEditorModel
        {
            Query = query,
            Choices = [.. all.Select(m => new NpOption(Str(m.Id), Describe(m)))],
            Menu = current,
            Items = current is null || locationsTab ? [] : await RowsAsync(current, query, cancellationToken),
            Locations = current is null ? [] : Locations(all, current),
            LocationsTab = locationsTab,
            ShowLocationsTab = declared.Count > 0 && (locationsTab || all.Count > 0),
            Assignments = [.. declared.Select(d => new MenuAssignmentRow(d.Key, string.IsNullOrWhiteSpace(d.Value) ? d.Key : d.Value, assigned.TryGetValue(d.Key, out var owner) ? owner : null))],
            MenuOptions = [.. all.Select(static m => new NpOption(Str(m.Id), Excerpt(m.Name, 40)))],
            UseLocation = query.Text("use-location"),
            Errors = query.Text("error") is { } packed ? [.. packed.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [],
            Creating = creating,
            AddPanel = query.Text("add"),
            Types = [.. adminTypes.Select(t => new NpOption(t.Name, admin.Localize(t.PluginId, t.Label)))],
            Type = type,
            Contents = type is null || locationsTab ? [] : await ContentsAsync(type, query.Text("qc"), cancellationToken),
            Taxonomies = [.. taxonomies.All.Select(t => new NpOption(t.Name, string.IsNullOrEmpty(t.Label) ? t.Name : admin.Localize(t.PluginId, t.Label)))],
            Taxonomy = taxonomy,
            Terms = taxonomy is null || locationsTab ? [] : await TermsAsync(taxonomy, query.Text("qt"), cancellationToken),
            SelfUrl = query.ToString(),
            CloseUrl = all.Count == 0 ? CloseWithoutMenus(query.Without(["new", "error", "use-location"])) : query.Without(["new", "error", "use-location"]),
        };
    }

    /// <summary>当前主题连同父主题链声明的菜单位置（位置名 → 显示名，顺序与前台 <c>{% menu %}</c> 一致）。</summary>
    /// <returns>位置；没有主题为空。</returns>
    public IReadOnlyDictionary<string, string> DeclaredLocations() => ThemeChains.MenuLocations(themes, admin.Descriptor.Theme);

    /// <summary>名字截到 <paramref name="length"/> 个字，截了就加「…」（WordPress 的 <c>wp_html_excerpt(…, 40, '&amp;hellip;')</c>）。</summary>
    /// <param name="text">名字。</param>
    /// <param name="length">最多几个字。</param>
    /// <returns>截好的。</returns>
    public static string Excerpt(string text, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= length)
        {
            return text;
        }

        // 不把代理对切成两半
        var cut = char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
        return text[..cut] + "…";
    }

    /// <summary>
    /// 「添加至菜单」脚本请求的那几行（WordPress 的 <c>add-menu-item</c>：返回菜单项的 HTML，追加到菜单结构末尾，保存菜单时才真的存）。
    /// </summary>
    /// <param name="kind">种类。</param>
    /// <param name="targets">内容或术语 ID（内容 / 术语项）。</param>
    /// <param name="label">标签（自定义链接）。</param>
    /// <param name="url">地址（自定义链接；空的是分组标题）。</param>
    /// <param name="start">新键从几开始编号（<c>n{start}</c>、<c>n{start+1}</c>……）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新行（深度 0）。</returns>
    public async Task<IReadOnlyList<MenuItemRow>> PendingRowsAsync(string kind, IReadOnlyList<long> targets, string? label, string? url, int start, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(targets);
        var items = kind switch
        {
            MenuItemKinds.Content or MenuItemKinds.Term => targets.Select(t => new MenuItem { Id = 0, MenuId = 0, Kind = kind, TargetId = t }).ToList(),
            _ => [new MenuItem { Id = 0, MenuId = 0, Kind = string.IsNullOrWhiteSpace(url) ? MenuItemKinds.Custom : MenuItemKinds.Url, Url = url?.Trim(), Label = label?.Trim() ?? "" }],
        };
        var resolver = await ResolverAsync(items, cancellationToken);
        var none = new MenuItemMoves(false, false, false, false, null, null);
        return [.. items.Select((item, i) => resolver.Row(item, "n" + (start + i).ToString(CultureInfo.InvariantCulture), depth: 0, open: false, toggleUrl: "#", none, pending: true))];
    }

    /// <summary>没有菜单时「取消」回到的地址：带上 <c>new=0</c>，页面就不再自动弹新建。</summary>
    private static string CloseWithoutMenus(string url) => url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "new=0";

    /// <summary>把保存失败的原因拼进地址（与术语页同一套 <c>|</c> 分隔）。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>查询串里的值。</returns>
    public static string Pack(IReadOnlyList<string> messages) => TermListService.Pack(messages);

    /// <summary>菜单项树按先序拍成扁平表。</summary>
    /// <param name="menu">菜单。</param>
    /// <returns>键（ID）与深度。</returns>
    public static List<MenuFlatItem> Flatten(Menu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var byParent = menu.Items.ToLookup(static i => i.ParentId);
        var flat = new List<MenuFlatItem>(menu.Items.Count);
        Walk(null, 0);
        return flat;

        void Walk(long? parentId, int depth)
        {
            foreach (var item in byParent[parentId].OrderBy(static i => i.SortOrder).ThenBy(static i => i.Id))
            {
                flat.Add(new MenuFlatItem(Str(item.Id), depth));
                Walk(item.Id, depth + 1);
            }
        }
    }

    /// <summary>挪一项（照 WordPress nav-menu.js 的 <c>moveMenuItem</c>，连同子项一起挪）。</summary>
    /// <param name="translator">翻译器（挪不动的原因按语言出）。</param>
    /// <param name="flat">扁平表（会被改动）。</param>
    /// <param name="key">要挪的项。</param>
    /// <param name="move">挪法。</param>
    /// <returns>挪不动的原因；挪好了为 <see langword="null"/>。</returns>
    public static string? Move(IStringLocalizer translator, List<MenuFlatItem> flat, string key, MenuItemMove move)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(flat);
        var index = flat.FindIndex(i => i.Key == key);
        if (index < 0)
        {
            return translator["MenuAction.ThisItemNoLongerExists"].Value;
        }

        var depth = flat[index].Depth;
        var count = BlockLength(flat, index);
        switch (move)
        {
            case MenuItemMove.Up:
                if (index == 0)
                {
                    return translator["MenuEditor.AlreadyAtTheTop"].Value;
                }

                var prevDepth = flat[index - 1].Depth;
                if (index - 1 == 0 && depth != 0)
                {
                    Shift(flat, index, count, -depth);
                }
                else if (prevDepth != 0)
                {
                    Shift(flat, index, count, prevDepth - depth);
                }

                Relocate(flat, index, count, index - 1);
                return null;
            case MenuItemMove.Down:
                var after = index + count;
                if (after >= flat.Count)
                {
                    return translator["MenuEditor.AlreadyAtTheBottom"].Value;
                }

                var next = flat[after];
                if (BlockLength(flat, after) > 1)
                {
                    // 后一项有子项：成为它的第一个子项
                    Shift(flat, index, count, next.Depth + 1 - depth);
                }

                // 挪到后一项（不带它的子项，同 WordPress）后面
                Relocate(flat, index, count, after + 1 - count);
                return null;
            case MenuItemMove.Top:
                if (index == 0)
                {
                    return translator["MenuEditor.AlreadyAtTheTop"].Value;
                }

                Relocate(flat, index, count, 0);
                return null;
            case MenuItemMove.Left:
                if (depth == 0)
                {
                    return translator["MenuEditor.AlreadyAtTheTopLevel"].Value;
                }

                Shift(flat, index, count, -1);
                return null;
            default:
                if (index == 0 || ParentIndex(flat, index) == index - 1 || flat[index - 1].Depth < depth)
                {
                    return translator["MenuEditor.ThereIsNoItemAboveToMoveItUnder"].Value;
                }

                if (depth + 1 > MaxDepth)
                {
                    return translator["MenuEditor.MenusCanBeAtMostLevelsDeep"].Value;
                }

                Shift(flat, index, count, 1);
                return null;
        }
    }

    /// <summary>移除一项：它的子项升一级，留在原处（同 WordPress 的 <c>removeMenuItem</c>）。</summary>
    /// <param name="flat">扁平表（会被改动）。</param>
    /// <param name="key">要移除的项。</param>
    /// <returns>移掉了没有。</returns>
    public static bool Remove(List<MenuFlatItem> flat, string key)
    {
        ArgumentNullException.ThrowIfNull(flat);
        var index = flat.FindIndex(i => i.Key == key);
        if (index < 0)
        {
            return false;
        }

        var count = BlockLength(flat, index);
        Shift(flat, index + 1, count - 1, -1);
        flat.RemoveAt(index);
        return true;
    }

    /// <summary>把扁平表理顺：第一项是顶层，每项最多比前一项深一层，最深 11 层。</summary>
    /// <param name="flat">扁平表（会被改动）。</param>
    public static void Normalize(List<MenuFlatItem> flat)
    {
        ArgumentNullException.ThrowIfNull(flat);
        var previous = -1;
        for (var i = 0; i < flat.Count; i++)
        {
            var depth = Math.Clamp(flat[i].Depth, 0, Math.Min(previous + 1, MaxDepth));
            flat[i] = flat[i] with { Depth = depth };
            previous = depth;
        }
    }

    /// <summary>扁平表还原成树。</summary>
    /// <param name="flat">扁平表（已理顺）。</param>
    /// <param name="draftFor">按键取那一项的草稿（不带子项）；取不到的项连同子项丢掉。</param>
    /// <returns>菜单项树。</returns>
    public static List<MenuItemDraft> ToTree(IReadOnlyList<MenuFlatItem> flat, Func<string, MenuItemDraft?> draftFor)
    {
        ArgumentNullException.ThrowIfNull(flat);
        ArgumentNullException.ThrowIfNull(draftFor);
        var roots = new List<MenuItemDraft>();
        var stack = new List<List<MenuItemDraft>> { roots };
        var skipBelow = int.MaxValue;
        foreach (var entry in flat)
        {
            if (entry.Depth > skipBelow)
            {
                continue;
            }

            skipBelow = int.MaxValue;
            var depth = Math.Min(entry.Depth, stack.Count - 1);
            if (draftFor(entry.Key) is not { } draft)
            {
                skipBelow = depth;
                continue;
            }

            var children = new List<MenuItemDraft>();
            stack[depth].Add(draft with { Children = children });
            stack.RemoveRange(depth + 1, stack.Count - depth - 1);
            stack.Add(children);
        }

        return roots;
    }

    /// <summary>每一项能用的挪法（照 WordPress 的 <c>refreshAdvancedAccessibilityOfItem</c>）。</summary>
    /// <param name="flat">扁平表。</param>
    /// <param name="labelOf">按键取条上的标签。</param>
    /// <returns>与 <paramref name="flat"/> 一一对应。</returns>
    public static List<MenuItemMoves> Moves(IReadOnlyList<MenuFlatItem> flat, Func<string, string> labelOf)
    {
        ArgumentNullException.ThrowIfNull(flat);
        ArgumentNullException.ThrowIfNull(labelOf);
        var result = new List<MenuItemMoves>(flat.Count);
        for (var i = 0; i < flat.Count; i++)
        {
            var depth = flat[i].Depth;
            var sameDepthAfter = false;
            for (var j = i + 1; j < flat.Count && !sameDepthAfter; j++)
            {
                sameDepthAfter = flat[j].Depth == depth;
            }

            string? outFrom = null;
            if (depth > 0 && ParentIndex(flat, i) is var parent and >= 0)
            {
                outFrom = labelOf(flat[parent].Key);
            }

            string? under = null;
            if (i > 0 && ParentIndex(flat, i) != i - 1 && flat[i - 1].Depth >= depth && depth < MaxDepth)
            {
                for (var j = i - 1; j >= 0; j--)
                {
                    if (flat[j].Depth == depth)
                    {
                        under = labelOf(flat[j].Key);
                        break;
                    }
                }
            }

            result.Add(new MenuItemMoves(
                flat.Count > 1,
                Up: i != 0,
                Down: (i + 1 != flat.Count && i != 0) || (i == 0 && sameDepthAfter),
                Top: i != 0 && depth == 0,
                outFrom,
                under));
        }

        return result;
    }

    /// <summary>往顶层末尾追加菜单项（没有脚本时「添加至菜单」直接存）。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="menu">菜单。</param>
    /// <param name="added">要加的项。</param>
    /// <returns>改好的树。</returns>
    public static MenuTreeEdit Append(IStringLocalizer translator, Menu menu, IReadOnlyList<MenuItemDraft> added)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(added);
        if (added.Count == 0)
        {
            return new MenuTreeEdit(null, translator["AccountAction.NoItemsSelected"].Value);
        }

        var items = menu.ToDraft().Items.ToList();
        items.AddRange(added);
        return new MenuTreeEdit(items, null);
    }

    private static string Str(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>一项连同它的子项占几行。</summary>
    private static int BlockLength(List<MenuFlatItem> flat, int index)
    {
        var end = index + 1;
        while (end < flat.Count && flat[end].Depth > flat[index].Depth)
        {
            end++;
        }

        return end - index;
    }

    /// <summary>父项的下标；顶层为 -1。</summary>
    private static int ParentIndex(IReadOnlyList<MenuFlatItem> flat, int index)
    {
        for (var j = index - 1; j >= 0; j--)
        {
            if (flat[j].Depth < flat[index].Depth)
            {
                return j;
            }
        }

        return -1;
    }

    private static void Shift(List<MenuFlatItem> flat, int index, int count, int delta)
    {
        for (var i = index; i < index + count; i++)
        {
            flat[i] = flat[i] with { Depth = Math.Max(0, flat[i].Depth + delta) };
        }
    }

    /// <summary>把 <paramref name="index"/> 起的 <paramref name="count"/> 行挪到（拿掉它们之后的）<paramref name="target"/> 位置。</summary>
    private static void Relocate(List<MenuFlatItem> flat, int index, int count, int target)
    {
        var block = flat.GetRange(index, count);
        flat.RemoveRange(index, count);
        flat.InsertRange(Math.Clamp(target, 0, flat.Count), block);
    }

    /// <summary>菜单下拉里的一项（WordPress：名字，挂在位置上的后面跟「（当前设置为：位置）」）。</summary>
    private string Describe(Menu menu)
    {
        if (menu.Locations.Count == 0)
        {
            return menu.Name;
        }

        var declared = DeclaredLocations();
        var names = menu.Locations.Select(l => declared.TryGetValue(l, out var label) && !string.IsNullOrWhiteSpace(label) ? translator[label].Value : l);
        return translator["MenuEditor.CurrentlySetTo", menu.Name, string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), names)].Value;
    }

    private List<MenuLocationRow> Locations(IReadOnlyList<Menu> all, Menu current)
    {
        var declared = DeclaredLocations();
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
            rows.Add(Row(key, string.IsNullOrWhiteSpace(label) ? key : translator[label].Value, declared: true));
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
        return [.. page.Items.Select(c => new MenuCandidate(
            c.Id,
            c.Title.Length > 0 ? c.Title : translator["PublishPanel.NoTitle"].Value,
            ContentListService.DescribeStatus(c.Status, translator)?.Label))];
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
        var open = query.Text("item");
        var resolver = await ResolverAsync(menu.Items, cancellationToken);
        var byId = menu.Items.ToDictionary(static i => Str(i.Id));
        var flat = Flatten(menu);
        var moves = Moves(flat, key => resolver.Label(byId[key]));
        var rows = new List<MenuItemRow>(flat.Count);
        for (var i = 0; i < flat.Count; i++)
        {
            var key = flat[i].Key;
            var expanded = open == key;
            rows.Add(resolver.Row(
                byId[key],
                key,
                flat[i].Depth,
                expanded,
                expanded ? query.Without(["item", "error"]) : query.With("item", key, resetPage: false),
                moves[i],
                pending: false));
        }

        return rows;
    }

    /// <summary>查好一批菜单项要用的内容与术语。</summary>
    private async Task<Resolver> ResolverAsync(IReadOnlyList<MenuItem> items, CancellationToken cancellationToken)
    {
        var contentIds = items.Where(static i => i.Kind == MenuItemKinds.Content && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
        var termIds = items.Where(static i => i.Kind == MenuItemKinds.Term && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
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

        return new Resolver(byContent, byTerm, types, taxonomies, translator, admin);
    }

    /// <summary>把菜单项解析成行：标签、目标、种类徽标。</summary>
    private sealed class Resolver(Dictionary<long, Content> byContent, Dictionary<long, Term> byTerm, IContentTypeRegistry types, ITaxonomyRegistry taxonomies, IStringLocalizer translator, AdminContext admin)
    {
        public MenuItemRow Row(MenuItem item, string key, int depth, bool open, string toggleUrl, MenuItemMoves moves, bool pending) => new()
        {
            Key = key,
            Item = pending ? null : item,
            Kind = item.Kind,
            TargetId = item.TargetId,
            Label = Label(item),
            Value = item.Label,
            Url = item.Kind == MenuItemKinds.Url ? item.Url ?? "" : null,
            Placeholder = item.Kind is MenuItemKinds.Content or MenuItemKinds.Term ? Original(item) : null,
            TitleAttribute = item.TitleAttribute,
            OpenInNewTab = item.OpenInNewTab,
            CssClasses = item.CssClasses,
            Rel = item.Rel,
            Description = item.Description,
            Target = Target(item),
            Mono = item.Kind == MenuItemKinds.Url,
            KindLabel = Kind(item),
            Missing = Missing(item),
            Depth = depth,
            Open = open,
            ToggleUrl = toggleUrl,
            Moves = moves,
        };

        public string Label(MenuItem item) => item.Label.Length > 0 ? item.Label : Original(item) ?? translator["Menus.NoLabel"].Value;

        private string? Original(MenuItem item) => item.Kind switch
        {
            MenuItemKinds.Content when item.TargetId is { } id && byContent.TryGetValue(id, out var content) => content.Title.Length > 0 ? content.Title : translator["PublishPanel.NoTitle"].Value,
            MenuItemKinds.Term when item.TargetId is { } id && byTerm.TryGetValue(id, out var term) => term.Name,
            _ => null,
        };

        private bool Missing(MenuItem item) => item.Kind switch
        {
            MenuItemKinds.Content => item.TargetId is not { } id || !byContent.ContainsKey(id),
            MenuItemKinds.Term => item.TargetId is not { } id || !byTerm.ContainsKey(id),
            _ => false,
        };

        private string Target(MenuItem item) => item.Kind switch
        {
            MenuItemKinds.Content or MenuItemKinds.Term => Original(item) ?? translator["MenuEditor.TheTargetNoLongerExists"].Value,
            MenuItemKinds.Url => item.Url ?? "",
            _ => translator["MenuEditor.NoLink"].Value,
        };

        private string Kind(MenuItem item) => item.Kind switch
        {
            MenuItemKinds.Content when item.TargetId is { } id && byContent.TryGetValue(id, out var content) && types.Find(content.Type) is { } definition => admin.Localize(definition.PluginId, definition.Label),
            MenuItemKinds.Content => translator["CommandPalette.Content"].Value,
            MenuItemKinds.Term when item.TargetId is { } id && byTerm.TryGetValue(id, out var term) && taxonomies.Find(term.Taxonomy) is { Label.Length: > 0 } definition => admin.Localize(definition.PluginId, definition.Label),
            MenuItemKinds.Term => translator["MenuEditor.Term"].Value,
            MenuItemKinds.Url => translator["MenuEditor.CustomLinks"].Value,
            _ => translator["MenuEditor.GroupTitle"].Value,
        };
    }
}
