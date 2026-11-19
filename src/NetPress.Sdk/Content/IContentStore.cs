namespace NetPress.Contents;

/// <summary>支持以作者所见版本为前提的原子删除。</summary>
public interface IVersionedContentDeletion
{
    /// <summary>删除指定版本，不存在返回 false，已被他人修改时抛出 ContentConflictException。</summary>
    Task<bool> DeleteVersionAsync(long id, int expectedVersion, CancellationToken cancellationToken = default);
}

/// <summary>
/// 内容的读写入口。插件不直接操作核心数据库：每次写入都经过 slug 生成、<c>Content.Normalize</c>、<c>Content.Saving</c>（可否决）、
/// 并发检查、<c>Content.Saved</c> / <c>StatusChanged</c> / <c>Published</c>。请求作用域服务。
/// </summary>
public interface IContentStore
{
    /// <summary>保存（新建或修改）。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果：成功带内容，被否决带原因。</returns>
    /// <exception cref="ContentException">类型未注册、slug 不合法等。</exception>
    /// <exception cref="ContentConflictException">修改时版本号已过时（别人先改了）。</exception>
    /// <exception cref="ContentNotFoundException">修改的内容不存在。</exception>
    Task<ContentSaveResult> SaveAsync(ContentDraft draft, CancellationToken cancellationToken = default);

    /// <summary>按 ID 读取。</summary>
    /// <param name="id">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容；不存在为 <see langword="null"/>。</returns>
    Task<Content?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按类型与 slug 读取（任何状态）。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="slug">slug。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容；不存在为 <see langword="null"/>。</returns>
    Task<Content?> FindAsync(string type, string slug, CancellationToken cancellationToken = default);

    /// <summary>查询一页。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    Task<ContentPage> QueryAsync(ContentQuery query, CancellationToken cancellationToken = default);

    /// <summary>列出可复用于目标类型的公开自定义字段名，来源仅限无密码的已发布公开内容。</summary>
    /// <param name="targetType">使用这些字段名的内容类型。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>字段名，不含字段值。</returns>
    Task<string[]> ListPublicCustomFieldKeysAsync(string targetType, CancellationToken cancellationToken = default) => Task.FromResult(Array.Empty<string>());

    /// <summary>按状态计数（后台列表的状态标签页）：忽略查询里的状态与分页，其余条件照用；没有内容的状态不出现。不走查询缓存。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态 → 条数。</returns>
    Task<IReadOnlyDictionary<string, int>> CountByStatusAsync(ContentQuery query, CancellationToken cancellationToken = default);

    /// <summary>彻底删除（回收站只是 <see cref="ContentStatus.Trashed"/> 状态）。</summary>
    /// <param name="id">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>某条内容的修订，最新的在前。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="includeAutosaves">是否连自动保存一起。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>修订。</returns>
    Task<IReadOnlyList<Revision>> RevisionsAsync(long contentId, bool includeAutosaves = false, CancellationToken cancellationToken = default);

    /// <summary>只读取时间线所需的元数据，最新的在前，同一时间按修订 ID 降序。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="includeAutosaves">是否包括自动保存。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>不含正文的修订列表。</returns>
    async Task<IReadOnlyList<RevisionHeader>> RevisionHeadersAsync(long contentId, bool includeAutosaves = false, CancellationToken cancellationToken = default) =>
        [.. (await RevisionsAsync(contentId, includeAutosaves, cancellationToken)).OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id)
            .Select(static r => new RevisionHeader(r.Id, r.Kind, r.AuthorId, r.Title, r.CreatedAt))];

    /// <summary>读取内容的正式修订数量，不含自动保存。数据库实现只需计数。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>正式修订数。</returns>
    async Task<int> CountRevisionsAsync(long contentId, CancellationToken cancellationToken = default) =>
        (await RevisionsAsync(contentId, includeAutosaves: false, cancellationToken)).Count;

    /// <summary>按 ID 读一条修订。</summary>
    /// <param name="revisionId">修订 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>修订；不存在为 <see langword="null"/>。</returns>
    Task<Revision?> GetRevisionAsync(long revisionId, CancellationToken cancellationToken = default);

    /// <summary>读取指定编辑者在这篇内容上的最近一次自动保存。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="authorId">实际执行自动保存的用户 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>该编辑者的自动保存；没有则返回 <see langword="null"/>。</returns>
    async Task<Revision?> GetAutosaveAsync(long contentId, long authorId, CancellationToken cancellationToken = default) =>
        (await RevisionsAsync(contentId, includeAutosaves: true, cancellationToken))
            .Where(r => r.Kind == RevisionKind.Autosave && r.AuthorId == authorId).OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id).FirstOrDefault();

    /// <summary>把内容恢复到某条修订（标题、摘要、正文、字段），走完整的保存路径，并触发 <c>Content.Restored</c>。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="revisionId">修订 ID（必须属于该内容）。</param>
    /// <param name="version">读到的内容版本号，做并发检查。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存结果。</returns>
    /// <exception cref="ContentNotFoundException">内容或修订不存在。</exception>
    Task<ContentSaveResult> RestoreAsync(long contentId, long revisionId, int version, CancellationToken cancellationToken = default);

    /// <summary>只在修订仍是作者读到的快照时恢复。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="revisionId">修订 ID。</param>
    /// <param name="version">内容版本号。</param>
    /// <param name="revisionAt">比较页读取的修订时间。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存结果。</returns>
    /// <exception cref="ContentConflictException">修订已变更或存储无法核验快照。</exception>
    Task<ContentSaveResult> RestoreSnapshotAsync(long contentId, long revisionId, int version, DateTimeOffset revisionAt, CancellationToken cancellationToken = default) =>
        Task.FromException<ContentSaveResult>(new ContentConflictException("无法核验要恢复的修订快照。"));

    /// <summary>自动保存：每人每篇只保留一条，不校验、不触发保存钩子、不碰正式内容。</summary>
    /// <param name="draft">草稿（必须带 <see cref="ContentDraft.Id"/>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>这条自动保存。</returns>
    /// <exception cref="ContentException">没有 ID，或类型不支持修订。</exception>
    Task<Revision> AutosaveAsync(ContentDraft draft, CancellationToken cancellationToken = default);

    /// <summary>按旧 slug 找现在的内容（slug 改过之后旧地址自动跳转）。</summary>
    /// <param name="types">候选内容类型。</param>
    /// <param name="slug">旧 slug。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>现在的内容；没有为 <see langword="null"/>。</returns>
    Task<Content?> FindBySlugHistoryAsync(IReadOnlyList<string> types, string slug, CancellationToken cancellationToken = default);
}

/// <summary>生成 slug。中文默认保留（URL 编码），可换成拼音或 ID 的实现（见 20）。</summary>
public interface ISlugGenerator
{
    /// <summary>由标题生成 slug（不保证唯一，唯一性由内容存储保证）。</summary>
    /// <param name="title">标题。</param>
    /// <returns>slug；标题生不出来时为空字符串。</returns>
    string Generate(string title);
}

/// <summary>内容操作失败：类型未注册、slug 不合法、状态未知等。</summary>
public class ContentException : Exception
{
    /// <summary>创建异常。</summary>
    public ContentException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public ContentException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public ContentException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>修改的内容不存在。</summary>
public sealed class ContentNotFoundException : ContentException
{
    /// <summary>创建异常。</summary>
    public ContentNotFoundException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public ContentNotFoundException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public ContentNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常并记下 ID。</summary>
    /// <param name="id">内容 ID。</param>
    public ContentNotFoundException(long id)
        : base($"内容 {id} 不存在")
    {
        Id = id;
    }

    /// <summary>内容 ID。</summary>
    public long Id { get; }
}

/// <summary>乐观并发冲突：读到的版本号已过时，别人先改了。调用方应重新读取再改。</summary>
public sealed class ContentConflictException : ContentException
{
    /// <summary>创建异常。</summary>
    public ContentConflictException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public ContentConflictException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public ContentConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常并记下 ID 与版本。</summary>
    /// <param name="id">内容 ID。</param>
    /// <param name="expectedVersion">草稿里的版本号。</param>
    public ContentConflictException(long id, int expectedVersion)
        : base($"内容 {id} 已被别人修改（草稿里的版本号 {expectedVersion} 已过时），请重新读取后再改")
    {
        Id = id;
        ExpectedVersion = expectedVersion;
    }

    /// <summary>内容 ID。</summary>
    public long Id { get; }

    /// <summary>草稿里的版本号。</summary>
    public int ExpectedVersion { get; }
}
