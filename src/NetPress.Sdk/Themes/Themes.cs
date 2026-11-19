using NetPress.Blocks;

namespace NetPress.Themes;

/// <summary>用户在后台（或经 API / 命令行）保存的模板覆盖：五层查找里的第一层，按主题 ID 存库（16「在哪里找」）。</summary>
/// <param name="Id">内部主键。</param>
/// <param name="ThemeId">主题 ID。</param>
/// <param name="Path">主题包内的相对路径，如 <c>templates/single.liquid</c>。</param>
/// <param name="Content">模板内容。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="UpdatedAt">更新时间。</param>
/// <param name="Version">版本。</param>
public sealed record TemplateOverride(long Id, string ThemeId, string Path, string Content, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version);

/// <summary>模板校验结果：错误阻止保存，警告只是提示（如 <c>raw</c>）。</summary>
/// <param name="Errors">错误。</param>
/// <param name="Warnings">警告。</param>
public sealed record TemplateValidationResult(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    /// <summary>没有错误。</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>模板校验：能否解析，布局是否带 <c>{% head %}</c> / <c>{% footer %}</c> / <c>{% renderbody %}</c>，<c>raw</c> 提示。每个 Shell 一份。</summary>
public interface ITemplateValidator
{
    /// <summary>校验。</summary>
    /// <param name="path">主题包内的相对路径（决定校验规则）。</param>
    /// <param name="content">模板内容。</param>
    /// <returns>结果。</returns>
    TemplateValidationResult Validate(string path, string content);
}

/// <summary>保存模板覆盖的结果。</summary>
public sealed record TemplateSaveResult
{
    private TemplateSaveResult()
    {
    }

    /// <summary>是否被拒绝（校验没通过）。</summary>
    public bool Vetoed => Override is null;

    /// <summary>保存后的覆盖。</summary>
    public TemplateOverride? Override { get; private init; }

    /// <summary>错误。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>警告。</summary>
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="saved">覆盖。</param>
    /// <param name="warnings">警告。</param>
    /// <returns>结果。</returns>
    public static TemplateSaveResult Saved(TemplateOverride saved, IReadOnlyList<string>? warnings = null) => new() { Override = saved, Warnings = warnings ?? [] };

    /// <summary>拒绝。</summary>
    /// <param name="messages">错误。</param>
    /// <returns>结果。</returns>
    public static TemplateSaveResult Rejected(IReadOnlyList<string> messages) => new() { Messages = messages };
}

/// <summary>模板覆盖的存储（数据库层）。保存与删除会让当前主题链的模板缓存失效，改动立即生效。请求作用域。</summary>
public interface ITemplateOverrideStore
{
    /// <summary>某个主题的全部覆盖。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>覆盖，按路径排序。</returns>
    Task<IReadOnlyList<TemplateOverride>> ListAsync(string themeId, CancellationToken cancellationToken = default);

    /// <summary>读一条。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>覆盖；没有为 <see langword="null"/>。</returns>
    Task<TemplateOverride?> GetAsync(string themeId, string path, CancellationToken cancellationToken = default);

    /// <summary>保存（新建或替换）。先校验，错误即拒绝。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">相对路径：<c>templates/ | parts/ | layouts/ | blocks/</c> 下的 <c>.liquid</c>，或 <c>templates/ | patterns/</c> 下的 <c>.json</c>。</param>
    /// <param name="content">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<TemplateSaveResult> SaveAsync(string themeId, string path, string content, CancellationToken cancellationToken = default);

    /// <summary>按打开时的版本保存模板；版本不符时不写入。旧存储须显式实现，不能降级为无版本覆盖。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="content">模板内容。</param>
    /// <param name="expectedVersion">期望版本；<see langword="null"/> 表示尚无数据库覆盖，零是已有覆盖的合法初始版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存或校验结果；版本冲突为 <see langword="null"/>。</returns>
    /// <exception cref="NotSupportedException">存储未实现版本化保存。</exception>
    Task<TemplateSaveResult?> TrySaveAsync(string themeId, string path, string content, int? expectedVersion, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>删除覆盖（恢复主题文件）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(string themeId, string path, CancellationToken cancellationToken = default);
}

/// <summary>模板文件来自五层查找的哪一层（16「在哪里找」）。</summary>
public enum ThemeFileLayer
{
    /// <summary>这个主题自己的目录。</summary>
    Theme,

    /// <summary>父主题的目录。</summary>
    Parent,

    /// <summary>核心兜底模板。</summary>
    Core,
}

/// <summary>主题（含父主题与核心兜底）里一个可以覆盖的模板文件。</summary>
/// <param name="Path">主题包内的相对路径，如 <c>templates/single.liquid</c>。</param>
/// <param name="Layer">来自哪一层。</param>
/// <param name="ThemeId">提供它的主题 ID；核心兜底为 <see langword="null"/>。</param>
/// <param name="Overridden">这个主题是否已有它的用户覆盖。</param>
public sealed record ThemeFile(string Path, ThemeFileLayer Layer, string? ThemeId, bool Overridden);

/// <summary>主题的模板文件清单：后台「新建覆盖」的候选，以及没有覆盖时编辑区预填的原内容。每个请求一份。</summary>
public interface IThemeFileCatalog
{
    /// <summary>某个主题及其父主题、核心兜底里全部可覆盖的模板文件（子主题遮住父主题同名的）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>文件，按路径排序；主题不存在为空列表。</returns>
    Task<IReadOnlyList<ThemeFile>> ListAsync(string themeId, CancellationToken cancellationToken = default);

    /// <summary>读模板文件在主题链（或核心兜底）里的原内容，不含用户覆盖。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容；哪一层都没有为 <see langword="null"/>。</returns>
    Task<string?> ReadAsync(string themeId, string path, CancellationToken cancellationToken = default);
}

/// <summary>区域里用户放置的区块（<c>{% region 'sidebar' %}</c> 渲染它），按主题与区域名存库。</summary>
/// <param name="Id">内部主键。</param>
/// <param name="ThemeId">主题 ID。</param>
/// <param name="Region">区域名（主题清单 <c>regions</c> 里声明的）。</param>
/// <param name="Body">区块树。</param>
/// <param name="UpdatedAt">更新时间。</param>
/// <param name="Version">版本。</param>
public sealed record RegionContent(long Id, string ThemeId, string Region, BlockTree Body, DateTimeOffset UpdatedAt, int Version);

/// <summary>区域内容的存储。请求作用域。</summary>
public interface IRegionStore
{
    /// <summary>某个主题的全部区域内容。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>区域内容。</returns>
    Task<IReadOnlyList<RegionContent>> ListAsync(string themeId, CancellationToken cancellationToken = default);

    /// <summary>读一个区域。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容；没有为 <see langword="null"/>。</returns>
    Task<RegionContent?> GetAsync(string themeId, string region, CancellationToken cancellationToken = default);

    /// <summary>保存（区块树按当前用户的能力清洗）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="body">区块树。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存后的内容。</returns>
    Task<RegionContent> SaveAsync(string themeId, string region, BlockTree body, CancellationToken cancellationToken = default);

    /// <summary>按打开时的版本保存区域。没有覆盖时传空；版本不符时不写入。</summary>
    Task<RegionContent?> TrySaveAsync(string themeId, string region, BlockTree body, VisualEntityVersion? expected, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>当前区域及其正式保存的快照，最新版本在前；缺少覆盖时为空。</summary>
    Task<IReadOnlyList<RegionContent>> HistoryAsync(string themeId, string region, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RegionContent>>([]);

    /// <summary>清空区域。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(string themeId, string region, CancellationToken cancellationToken = default);

    /// <summary>仅在当前覆盖的标识和版本匹配时删除覆盖及其修订。</summary>
    /// <returns>已删除为 <see langword="true"/>，缺失或版本不匹配为 <see langword="false"/>。</returns>
    Task<bool> TryDeleteAsync(string themeId, string region, VisualEntityVersion expected, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}

/// <summary>一个前台表单的声明：<c>{% form 'comment' %}</c> 按名字找到 action（16「核心提供的标签」）。</summary>
/// <param name="Name">名字。</param>
/// <param name="Action">提交地址。</param>
/// <param name="Method">方法，缺省 <c>post</c>。</param>
public sealed record FormDefinition(string Name, string Action, string Method = "post")
{
    /// <summary>声明它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>前台表单注册表：核心登记 <c>login / logout / comment</c>（评论模块启用时），插件在 <c>Configure</c> 里登记自己的（如前端投稿）；冻结后只读。</summary>
public interface IFormRegistry : IRegistry
{
    /// <summary>全部表单。</summary>
    IReadOnlyList<FormDefinition> All { get; }

    /// <summary>登记。</summary>
    /// <param name="name">名字：小写字母开头，可含数字、点、连字符。</param>
    /// <param name="action">提交地址（站内路径）。</param>
    /// <param name="method">方法。</param>
    void Add(string name, string action, string method = "post");

    /// <summary>按名字找。</summary>
    /// <param name="name">名字。</param>
    /// <returns>声明；没有为 <see langword="null"/>。</returns>
    FormDefinition? Find(string name);
}
