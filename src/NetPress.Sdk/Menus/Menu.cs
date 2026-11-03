using System.Text.Json;
using NetPress.Contents;

namespace NetPress.Menus;

/// <summary>菜单项的种类（17「menus / menu_items」）。</summary>
public static class MenuItemKinds
{
    /// <summary>指向一条内容，渲染时取它的固定链接；内容未发布则不输出。</summary>
    public const string Content = "content";

    /// <summary>指向一个术语归档。</summary>
    public const string Term = "term";

    /// <summary>任意地址。</summary>
    public const string Url = "url";

    /// <summary>自定义：只有标签（分组标题、下拉的父项），地址由插件或主题决定。</summary>
    public const string Custom = "custom";

    /// <summary>全部种类。</summary>
    public static IReadOnlyList<string> All { get; } = [Content, Term, Url, Custom];
}

/// <summary>一个菜单项（扁平存储，<see cref="ParentId"/> 表示层级）。</summary>
public sealed record MenuItem
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>所属菜单。</summary>
    public required long MenuId { get; init; }

    /// <summary>父项；顶层为 <see langword="null"/>。</summary>
    public long? ParentId { get; init; }

    /// <summary>同级顺序。</summary>
    public int SortOrder { get; init; }

    /// <summary>种类，见 <see cref="MenuItemKinds"/>。</summary>
    public required string Kind { get; init; }

    /// <summary>目标：内容 ID 或术语 ID。</summary>
    public long? TargetId { get; init; }

    /// <summary>地址（<see cref="MenuItemKinds.Url"/>）。</summary>
    public string? Url { get; init; }

    /// <summary>标签；指向内容或术语时为空则用它们的标题。</summary>
    public string Label { get; init; } = "";

    /// <summary>title 属性（WordPress 菜单项的 <c>attr_title</c>）：和标签不同时前台输出到 <c>&lt;a title&gt;</c>。纯文本，最长 200。</summary>
    public string TitleAttribute { get; init; } = "";

    /// <summary>在新标签页中打开链接（WordPress 的 <c>target="_blank"</c>）。</summary>
    public bool OpenInNewTab { get; init; }

    /// <summary>CSS 类（可选），空格分隔、已清洗（只留 A–Z a–z 0–9 _ -，同 <c>sanitize_html_class</c>），前台加在 <c>&lt;li&gt;</c> 上。</summary>
    public string CssClasses { get; init; } = "";

    /// <summary>链接关系（XFN），空格分隔、已清洗，前台输出到 <c>&lt;a rel&gt;</c>。</summary>
    public string Rel { get; init; } = "";

    /// <summary>描述（纯文本）：经典主题不输出，主题要用就从模板里读。</summary>
    public string Description { get; init; } = "";

    /// <summary>插件挂的字段（图标……）。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>按值比较。</summary>
    /// <param name="other">另一项。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(MenuItem? other) =>
        other is not null
        && Id == other.Id && MenuId == other.MenuId && ParentId == other.ParentId && SortOrder == other.SortOrder && Kind == other.Kind
        && TargetId == other.TargetId && Url == other.Url && Label == other.Label
        && TitleAttribute == other.TitleAttribute && OpenInNewTab == other.OpenInNewTab && CssClasses == other.CssClasses && Rel == other.Rel && Description == other.Description
        && ContentFields.Equal(Fields, other.Fields);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, MenuId, ParentId, SortOrder, Kind, TargetId, Url, Label);
}

/// <summary>一个菜单：名字、挂在哪些位置、扁平的菜单项。</summary>
public sealed record Menu
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>名字。</summary>
    public required string Name { get; init; }

    /// <summary>slug，唯一。</summary>
    public required string Slug { get; init; }

    /// <summary>挂在哪些主题位置上（<c>theme.json</c> 的 <c>menus</c>）。一个位置只能挂一个菜单。</summary>
    public IReadOnlyList<string> Locations { get; init; } = [];

    /// <summary>菜单项，按父项与顺序排好。</summary>
    public IReadOnlyList<MenuItem> Items { get; init; } = [];

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>最后更新时间。</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>乐观并发版本号。</summary>
    public required int Version { get; init; }

    /// <summary>按值比较（位置与菜单项按序列比）。</summary>
    /// <param name="other">另一个菜单。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(Menu? other) =>
        other is not null
        && Id == other.Id && Name == other.Name && Slug == other.Slug && Locations.SequenceEqual(other.Locations) && Items.SequenceEqual(other.Items)
        && CreatedAt == other.CreatedAt && UpdatedAt == other.UpdatedAt && Version == other.Version;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Name, Slug, Version, Items.Count);

    /// <summary>转成草稿（菜单项转成树）以便修改后保存。</summary>
    /// <returns>草稿。</returns>
    public MenuDraft ToDraft() => new()
    {
        Id = Id,
        Version = Version,
        Name = Name,
        Slug = Slug,
        Locations = Locations,
        Items = BuildTree(null),
    };

    private List<MenuItemDraft> BuildTree(long? parentId) =>
        [.. Items.Where(i => i.ParentId == parentId).OrderBy(static i => i.SortOrder).Select(i => new MenuItemDraft(i.Kind)
        {
            Id = i.Id,
            Label = i.Label,
            TargetId = i.TargetId,
            Url = i.Url,
            TitleAttribute = i.TitleAttribute,
            OpenInNewTab = i.OpenInNewTab,
            CssClasses = i.CssClasses,
            Rel = i.Rel,
            Description = i.Description,
            Fields = i.Fields,
            Children = BuildTree(i.Id),
        })];
}

/// <summary>要保存的菜单：菜单项按树给出，保存时整体替换。</summary>
public sealed record MenuDraft
{
    /// <summary>已有菜单的 ID；新菜单为 <see langword="null"/>。</summary>
    public long? Id { get; init; }

    /// <summary>读到的版本号。</summary>
    public int Version { get; init; }

    /// <summary>名字。</summary>
    public string Name { get; init; } = "";

    /// <summary>slug；为空由名字生成并保证唯一。</summary>
    public string? Slug { get; init; }

    /// <summary>挂在哪些位置上。</summary>
    public IReadOnlyList<string> Locations { get; init; } = [];

    /// <summary>菜单项树。</summary>
    public IReadOnlyList<MenuItemDraft> Items { get; init; } = [];

    /// <summary>是否新菜单。</summary>
    public bool IsNew => Id is null;
}

/// <summary>要保存的一个菜单项（树节点）。</summary>
/// <param name="Kind">种类，见 <see cref="MenuItemKinds"/>。</param>
public sealed record MenuItemDraft(string Kind)
{
    /// <summary>已有项的 ID（保存时整体替换，仅供对照）。</summary>
    public long? Id { get; init; }

    /// <summary>标签。</summary>
    public string? Label { get; init; }

    /// <summary>目标：内容 ID 或术语 ID。</summary>
    public long? TargetId { get; init; }

    /// <summary>地址。</summary>
    public string? Url { get; init; }

    /// <summary>title 属性；<see langword="null"/> 存空。</summary>
    public string? TitleAttribute { get; init; }

    /// <summary>在新标签页中打开链接。</summary>
    public bool OpenInNewTab { get; init; }

    /// <summary>CSS 类，空格分隔；保存时清洗。</summary>
    public string? CssClasses { get; init; }

    /// <summary>链接关系（XFN），空格分隔；保存时清洗。</summary>
    public string? Rel { get; init; }

    /// <summary>描述。</summary>
    public string? Description { get; init; }

    /// <summary>字段值。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>子项。</summary>
    public IReadOnlyList<MenuItemDraft> Children { get; init; } = [];
}

/// <summary>渲染用的菜单项：标签与地址已解析，子项成树。指向未发布内容的项不会出现。</summary>
/// <param name="Item">原始菜单项。</param>
/// <param name="Label">显示标签。</param>
/// <param name="Url">地址；自定义项没有。</param>
/// <param name="Children">子项。</param>
public sealed record ResolvedMenuItem(MenuItem Item, string Label, string? Url, IReadOnlyList<ResolvedMenuItem> Children)
{
    /// <summary>指向的对象：内容项是内容类型名、术语项是分类法名、其余为 <see langword="null"/>（WordPress 的 <c>menu-item-object-*</c>）。</summary>
    public string? ObjectName { get; init; }
}

/// <summary>保存菜单的结果。</summary>
public sealed record MenuSaveResult
{
    private MenuSaveResult()
    {
    }

    /// <summary>是否没存成。</summary>
    public bool Vetoed => Menu is null;

    /// <summary>保存后的菜单；没存成为 <see langword="null"/>。</summary>
    public Menu? Menu { get; private init; }

    /// <summary>原因；成功时为空。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="menu">保存后的菜单。</param>
    /// <returns>结果。</returns>
    public static MenuSaveResult Saved(Menu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        return new MenuSaveResult { Menu = menu };
    }

    /// <summary>没存成。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>结果。</returns>
    public static MenuSaveResult Rejected(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return new MenuSaveResult { Messages = messages };
    }
}

/// <summary>菜单的读写入口。请求作用域服务。</summary>
public interface IMenuStore
{
    /// <summary>保存（新建或修改）：名字非空、slug 唯一、菜单项种类与目标合法；菜单项整体替换；位置被别的菜单占着就从它那里摘下。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    /// <exception cref="ContentNotFoundException">修改的菜单不存在。</exception>
    /// <exception cref="ContentConflictException">版本号已过时。</exception>
    Task<MenuSaveResult> SaveAsync(MenuDraft draft, CancellationToken cancellationToken = default);

    /// <summary>按 ID 读取。</summary>
    /// <param name="id">菜单 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>菜单；不存在为 <see langword="null"/>。</returns>
    Task<Menu?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按 slug 读取。</summary>
    /// <param name="slug">slug。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>菜单；不存在为 <see langword="null"/>。</returns>
    Task<Menu?> FindAsync(string slug, CancellationToken cancellationToken = default);

    /// <summary>全部菜单，按名字。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>菜单。</returns>
    Task<IReadOnlyList<Menu>> AllAsync(CancellationToken cancellationToken = default);

    /// <summary>某个位置上的菜单。</summary>
    /// <param name="location">位置名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>菜单；没挂为 <see langword="null"/>。</returns>
    Task<Menu?> ForLocationAsync(string location, CancellationToken cancellationToken = default);

    /// <summary>某个位置上的菜单解析成渲染用的树：内容项取固定链接（未发布的去掉）、术语项取归档链接。</summary>
    /// <param name="location">位置名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>顶层项；没挂菜单为空。</returns>
    Task<IReadOnlyList<ResolvedMenuItem>> ResolveAsync(string location, CancellationToken cancellationToken = default);

    /// <summary>供空导航区块使用的经典菜单，优先主菜单；第三方存储默认使用 primary 位置。</summary>
    Task<IReadOnlyList<ResolvedMenuItem>> ResolveFallbackAsync(CancellationToken cancellationToken = default) =>
        ResolveAsync("primary", cancellationToken);

    /// <summary>删除菜单（菜单项一并删除）。</summary>
    /// <param name="id">菜单 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 「管理位置」（WordPress nav-menus.php?action=locations）：按位置改挂菜单。只改给了的位置（合并语义），值为 <see langword="null"/> 表示摘下；
    /// 一个位置只挂一个菜单，原来挂着的菜单从它那里摘掉。被改到的菜单版本号加一。
    /// </summary>
    /// <param name="assignments">位置名 → 菜单 ID（<see langword="null"/> 摘下）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改完后全部「位置 → 菜单 ID」。</returns>
    /// <exception cref="ContentNotFoundException">给的菜单不存在。</exception>
    /// <exception cref="ContentConflictException">读出到保存之间别人改了其中要动的菜单。</exception>
    /// <exception cref="ArgumentException">位置名不合法。</exception>
    Task<IReadOnlyDictionary<string, long>> AssignLocationsAsync(IReadOnlyDictionary<string, long?> assignments, CancellationToken cancellationToken = default);
}
