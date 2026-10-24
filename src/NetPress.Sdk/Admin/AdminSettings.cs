using NetPress.Contents.Fields;

namespace NetPress.Admin;

/// <summary>
/// 一个声明式设置页（35 P23）：设置键、标题、说明、能力、字段声明。值存在通用设置存储（<c>ISettingStore</c>）里，键就是 <see cref="Key"/>，
/// 一行 JSON 对象，字段名 = JSON 属性名——模块用源生成的类型读它时，属性名要与字段名一致（一般是 camelCase）。
/// 后台按声明渲染 <c>/admin/settings/{key}</c>（字段编辑器注册表），REST 为 <c>GET / PUT /api/v1/settings/{key}</c>。
/// </summary>
public sealed record AdminSettingsPage
{
    /// <summary>设置键（<c>ISettingStore</c> 的键，也是地址段）：小写字母开头，可含字母、数字、点、连字符、下划线。</summary>
    public required string Key { get; init; }

    /// <summary>标题（也是「设置」菜单里的子项名）。</summary>
    public required string Title { get; init; }

    /// <summary>页面说明（一两句）。</summary>
    public string? Description { get; init; }

    /// <summary>打开与保存需要的能力；缺省 <c>site:settings</c>。</summary>
    public string Capability { get; init; } = Users.Capabilities.SiteSettings;

    /// <summary>菜单里的顺序（小的在前）。</summary>
    public int Order { get; init; } = 100;

    /// <summary>字段声明（顺序即显示顺序）。</summary>
    public IReadOnlyList<FieldDefinition> Fields { get; init; } = [];

    /// <summary>登记它的插件 ID（核心为空）。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>声明一个设置页：<c>shell.Admin.Settings.Add("netpress.seo", page => page.Title("搜索引擎").Fields(f => f.Boolean("openGraph", "输出 Open Graph", defaultValue: true)))</c>。</summary>
public sealed class AdminSettingsBuilder
{
    private readonly string _key;
    private readonly string _pluginId;
    private string _title;
    private string? _description;
    private string _capability = Users.Capabilities.SiteSettings;
    private int _order = 100;
    private IReadOnlyList<FieldDefinition> _fields = [];

    /// <summary>新建。</summary>
    /// <param name="key">设置键。</param>
    /// <param name="pluginId">登记它的插件。</param>
    public AdminSettingsBuilder(string key, string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(pluginId);
        _key = key;
        _pluginId = pluginId;
        _title = key;
    }

    /// <summary>标题。</summary>
    /// <param name="title">标题。</param>
    /// <returns>构建器。</returns>
    public AdminSettingsBuilder Title(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        _title = title;
        return this;
    }

    /// <summary>说明。</summary>
    /// <param name="description">说明。</param>
    /// <returns>构建器。</returns>
    public AdminSettingsBuilder Description(string? description)
    {
        _description = description;
        return this;
    }

    /// <summary>需要的能力（缺省 <c>site:settings</c>）。</summary>
    /// <param name="capability">能力名。</param>
    /// <returns>构建器。</returns>
    public AdminSettingsBuilder Capability(string capability)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        _capability = capability;
        return this;
    }

    /// <summary>菜单顺序。</summary>
    /// <param name="order">顺序。</param>
    /// <returns>构建器。</returns>
    public AdminSettingsBuilder Order(int order)
    {
        _order = order;
        return this;
    }

    /// <summary>字段声明（与内容类型的字段同一套：文本、数字、布尔、日期、选项、媒体、关联……）。</summary>
    /// <param name="configure">声明。</param>
    /// <returns>构建器。</returns>
    public AdminSettingsBuilder Fields(Action<FieldsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        // 设置字段直接对应 JSON 属性，允许 camelCase；内容字段仍使用自己的 snake_case 规则。
        var builder = new FieldsBuilder([], static name => name is { Length: > 0 and <= 60 }
            && char.IsAsciiLetterLower(name[0]) && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'),
            "小写字母开头，只能含字母、数字、下划线，不超过 60 个字符");
        configure(builder);
        _fields = builder.Fields;
        return this;
    }

    /// <summary>生成声明。</summary>
    /// <returns>设置页。</returns>
    public AdminSettingsPage Build() => new()
    {
        Key = _key,
        Title = _title,
        Description = _description,
        Capability = _capability,
        Order = _order,
        Fields = _fields,
        PluginId = _pluginId,
    };
}

/// <summary>设置页注册表：插件在 <c>Configure</c> 里声明自己的设置页；同一个键只能登记一次。冻结后只读。</summary>
public interface IAdminSettingsRegistry : IRegistry
{
    /// <summary>全部设置页（按顺序）。</summary>
    IReadOnlyList<AdminSettingsPage> All { get; }

    /// <summary>按设置键查找；没有为 <see langword="null"/>。</summary>
    /// <param name="key">设置键。</param>
    /// <returns>设置页。</returns>
    AdminSettingsPage? Find(string key);

    /// <summary>声明一个设置页。</summary>
    /// <param name="key">设置键。</param>
    /// <param name="configure">声明。</param>
    void Add(string key, Action<AdminSettingsBuilder> configure);
}
