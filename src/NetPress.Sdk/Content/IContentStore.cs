namespace NetPress.Contents;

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

    /// <summary>彻底删除（回收站只是 <see cref="ContentStatus.Trashed"/> 状态）。</summary>
    /// <param name="id">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);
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
