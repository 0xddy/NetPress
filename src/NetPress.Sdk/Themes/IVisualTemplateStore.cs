using NetPress.Contents;

namespace NetPress.Themes;

/// <summary>发布实体的标识与版本，防止重建同名实体后接收旧画布的写入。</summary>
/// <param name="Id">持久化标识。</param>
/// <param name="Version">并发版本。</param>
public sealed record VisualEntityVersion(long Id, int Version);

/// <summary>画布打开时的页面模板。</summary>
/// <param name="Path">写入时使用的区块模板路径。</param>
/// <param name="Document">画布文档。</param>
/// <param name="Version">当前覆盖的版本；没有覆盖时为空。</param>
public sealed record VisualTemplateSnapshot(string Path, VisualTemplateDocument Document, VisualEntityVersion? Version);

/// <summary>已经发布的一版页面模板。</summary>
/// <param name="Version">模板版本。</param>
/// <param name="SavedAt">保存时间。</param>
/// <param name="Document">该版区块与模板信息。</param>
public sealed record VisualTemplateRevision(int Version, DateTimeOffset SavedAt, VisualTemplateDocument Document);

/// <summary>当前主题的区块模板发布、修订和复位。</summary>
public interface IVisualTemplateStore
{
    /// <summary>从模板或覆盖文件打开画布。</summary>
    Task<VisualTemplateSnapshot?> OpenAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>打开首页为最新文章时实际匹配的可视模板。</summary>
    Task<VisualTemplateSnapshot?> OpenFrontPageAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<VisualTemplateSnapshot?>(null);

    /// <summary>打开「阅读」设置指定的文章列表页使用的可视模板。</summary>
    Task<VisualTemplateSnapshot?> OpenPostsPageAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<VisualTemplateSnapshot?>(null);

    /// <summary>按当前主题的单篇模板层级打开指定内容使用的可视模板。</summary>
    Task<VisualTemplateSnapshot?> OpenForContentAsync(Content content, bool staticFrontPage, CancellationToken cancellationToken = default) =>
        Task.FromResult<VisualTemplateSnapshot?>(null);

    /// <summary>发布画布内容。版本不符时返回空。</summary>
    Task<TemplateSaveResult?> SaveAsync(string path, VisualTemplateDocument document, VisualEntityVersion? expected, CancellationToken cancellationToken = default);

    /// <summary>读取最新版本及仍保留的较早版本。</summary>
    Task<IReadOnlyList<VisualTemplateRevision>> HistoryAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>将选中的版本重新发布。没有该版本或发生冲突时返回空。</summary>
    Task<TemplateSaveResult?> RestoreAsync(string path, int revision, VisualEntityVersion expected, CancellationToken cancellationToken = default);

    /// <summary>删除用户覆盖，恢复主题文件或撤下用户新建的模板。</summary>
    Task<bool> ResetAsync(string path, VisualEntityVersion expected, CancellationToken cancellationToken = default);
}
