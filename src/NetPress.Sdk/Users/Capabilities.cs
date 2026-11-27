using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;

namespace NetPress.Users;

/// <summary>一个能力的定义：名字、说明、默认授予哪些角色（19「能力」）。</summary>
/// <param name="Name">能力名，<c>领域:对象:动作</c>。</param>
/// <param name="Description">说明。</param>
/// <param name="DefaultRoles">核心角色建出来时默认授予的角色。</param>
public sealed record CapabilityDefinition(string Name, string Description, IReadOnlyList<string> DefaultRoles)
{
    /// <summary>注册它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>
/// 能力注册表：插件在 <c>Configure</c> 里登记自己的能力；内容类型与分类法的能力在冻结时按注册表自动生成。
/// 停用插件后它登记的能力不再在注册表里，判定时即使角色表里还留着也会被忽略。
/// </summary>
public interface ICapabilityRegistry : IRegistry
{
    /// <summary>全部能力。</summary>
    IReadOnlyList<CapabilityDefinition> All { get; }

    /// <summary>登记一个能力；同名已存在则失败。</summary>
    /// <param name="name">能力名。</param>
    /// <param name="description">说明。</param>
    /// <param name="defaultRoles">默认授予的核心角色。</param>
    void Add(string name, string description, params IReadOnlyList<string> defaultRoles);

    /// <summary>按名查找。</summary>
    /// <param name="name">能力名。</param>
    /// <returns>定义；没有为 <see langword="null"/>。</returns>
    CapabilityDefinition? Find(string name);

    /// <summary>按当前语言显示能力说明；自动生成的内容与分类法能力同时翻译类型标签。</summary>
    /// <param name="name">能力名；未登记时原样返回。</param>
    /// <param name="translator">当前请求的翻译器。</param>
    /// <returns>本地化后的说明。</returns>
    string GetDescription(string name, IStringLocalizer translator);

    /// <summary>是否已登记。</summary>
    /// <param name="name">能力名。</param>
    /// <returns>登记了为 <see langword="true"/>。</returns>
    bool Contains(string name);

    /// <summary>某个内容类型的全部内容能力名（共用能力组的类型给出共用的那组）。</summary>
    /// <param name="capabilityType">内容类型名或能力组名。</param>
    /// <returns>能力名；没有这个类型为空。</returns>
    IReadOnlyList<string> ForContentType(string capabilityType);
}

/// <summary>核心能力名（19「能力」表）。</summary>
public static partial class Capabilities
{
    /// <summary>上传媒体。</summary>
    public const string MediaUpload = "media:upload";

    /// <summary>审核评论。</summary>
    public const string CommentsModerate = "comments:moderate";

    /// <summary>列出用户。</summary>
    public const string UsersList = "users:list";

    /// <summary>创建用户。</summary>
    public const string UsersCreate = "users:create";

    /// <summary>编辑用户。</summary>
    public const string UsersEdit = "users:edit";

    /// <summary>删除用户。</summary>
    public const string UsersDelete = "users:delete";

    /// <summary>改用户角色。</summary>
    public const string UsersPromote = "users:promote";

    /// <summary>站点设置。</summary>
    public const string SiteSettings = "site:settings";

    /// <summary>主题管理。</summary>
    public const string SiteThemes = "site:themes";

    /// <summary>插件管理。</summary>
    public const string SitePlugins = "site:plugins";

    /// <summary>诊断页。</summary>
    public const string SiteDiagnostics = "site:diagnostics";

    /// <summary>后台任务管理（入队、手动执行、重试与删除任务）。</summary>
    public const string SiteJobs = "site:jobs";

    /// <summary>导入（WordPress 的 <c>import</c>：工具 → 导入）。</summary>
    public const string SiteImport = "site:import";

    /// <summary>导出（WordPress 的 <c>export</c>：工具 → 导出）。</summary>
    public const string SiteExport = "site:export";

    /// <summary>可提交不经清洗的 HTML。</summary>
    public const string HtmlUnfiltered = "html:unfiltered";

    /// <summary>内容能力的动作：对自己的内容。</summary>
    public const string Create = "create";

    /// <summary>编辑自己的。</summary>
    public const string Edit = "edit";

    /// <summary>发布。</summary>
    public const string Publish = "publish";

    /// <summary>删除自己的。</summary>
    public const string Delete = "delete";

    /// <summary>编辑他人的。</summary>
    public const string EditOthers = "edit_others";

    /// <summary>删除他人的。</summary>
    public const string DeleteOthers = "delete_others";

    /// <summary>编辑已发布的。</summary>
    public const string EditPublished = "edit_published";

    /// <summary>读私有的。</summary>
    public const string ReadPrivate = "read_private";

    /// <summary>管理术语。</summary>
    public const string Manage = "manage";

    /// <summary>给内容打术语。</summary>
    public const string Assign = "assign";

    /// <summary>内容能力的全部动作。</summary>
    public static IReadOnlyList<string> ContentActions { get; } = [Create, Edit, Publish, Delete, EditOthers, DeleteOthers, EditPublished, ReadPrivate];

    /// <summary>内容能力名：<c>content:{类型}:{动作}</c>。</summary>
    /// <param name="capabilityType">能力组名（通常是内容类型名）。</param>
    /// <param name="action">动作。</param>
    /// <returns>能力名。</returns>
    public static string Content(string capabilityType, string action) => $"content:{capabilityType}:{action}";

    /// <summary>术语能力名：<c>terms:{分类法}:{动作}</c>。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="action"><see cref="Manage"/> 或 <see cref="Assign"/>。</param>
    /// <returns>能力名。</returns>
    public static string Terms(string taxonomy, string action) => $"terms:{taxonomy}:{action}";

    /// <summary>能力名是否合法：两到三段，每段小写字母开头，只含小写字母、数字、下划线、连字符。</summary>
    /// <param name="name">能力名。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValidName([NotNullWhen(true)] string? name) => name is not null && name.Length <= 120 && Pattern().IsMatch(name);

    [GeneratedRegex("^[a-z][a-z0-9_-]*(:[a-z][a-z0-9_-]*){1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
