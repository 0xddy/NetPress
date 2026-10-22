namespace NetPress.Contents;

/// <summary>一个内容状态的定义。</summary>
/// <param name="Name">状态名，如 <c>published</c>。</param>
/// <param name="Label">显示名。</param>
/// <param name="IsPublic">前台是否可见（主查询只取公开状态）。</param>
/// <param name="RequiredCapability">迁入该状态所需的能力（能力检查随身份模块加入）；<see langword="null"/> 不限。</param>
public sealed record ContentStatusDefinition(string Name, string Label, bool IsPublic, string? RequiredCapability = null)
{
    /// <summary>注册它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>
/// 内容状态注册表（17「状态与工作流」）：核心预置草稿、待审核、定时、已发布、私有、回收站；插件可加状态（如「法务审核中」）。
/// 任何迁移触发 <c>Content.StatusChanged.For(type)</c>，进入公开状态另外触发 <c>Content.Published</c>。
/// </summary>
public interface IContentStatusRegistry : IRegistry
{
    /// <summary>全部状态。</summary>
    IReadOnlyList<ContentStatusDefinition> All { get; }

    /// <summary>注册一个状态；同名已存在则失败。</summary>
    /// <param name="definition">定义。</param>
    void Add(ContentStatusDefinition definition);

    /// <summary>按名查找。</summary>
    /// <param name="name">状态名。</param>
    /// <returns>定义；没有为 <see langword="null"/>。</returns>
    ContentStatusDefinition? Find(string name);

    /// <summary>公开状态的名字。</summary>
    IReadOnlyList<string> PublicStatuses { get; }
}
