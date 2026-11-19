namespace NetPress.Caching;

/// <summary>统一的标签词表（20「缓存」）：保存时按标签精确失效。</summary>
public static class CacheTags
{
    /// <summary>全部内容查询。</summary>
    public const string Contents = "contents";

    /// <summary>跨内容的评论列表；任意评论写入或审核后失效。</summary>
    public const string Comments = "comments";

    /// <summary>整个 Shell（切换时清）。</summary>
    public const string Shell = "shell";

    /// <summary>不限类型的内容查询（保存任何类型的内容都失效）。</summary>
    public const string AnyType = "type:*";

    /// <summary>术语解析结果（任何术语变动都失效）。</summary>
    public const string Terms = "terms";

    /// <summary>主题相关（区域内容、模板派生物）。</summary>
    public const string Theme = "theme";

    /// <summary>某条内容。</summary>
    /// <param name="id">内容 ID。</param>
    /// <returns>标签。</returns>
    public static string Content(long id) => $"content:{id}";

    /// <summary>某个内容类型。</summary>
    /// <param name="type">类型名。</param>
    /// <returns>标签。</returns>
    public static string Type(string type) => $"type:{type}";

    /// <summary>某个术语。</summary>
    /// <param name="id">术语 ID。</param>
    /// <returns>标签。</returns>
    public static string Term(long id) => $"term:{id}";

    /// <summary>某个作者。</summary>
    /// <param name="id">用户 ID。</param>
    /// <returns>标签。</returns>
    public static string Author(long id) => $"author:{id}";

    /// <summary>某个菜单。</summary>
    /// <param name="id">菜单 ID。</param>
    /// <returns>标签。</returns>
    public static string Menu(long id) => $"menu:{id}";

    /// <summary>某组设置。</summary>
    /// <param name="key">设置键。</param>
    /// <returns>标签。</returns>
    public static string Settings(string key) => $"settings:{key}";
}

/// <summary>
/// 对象缓存：按键取或建，按标签失效。每个 Shell 一份，作用于进程内对象。具名分组见 <see cref="IGroupedObjectCache"/>。
/// 缓存的对象在多个请求间共享，只放不可变对象。
/// </summary>
public interface IObjectCache
{
    /// <summary>取缓存，没有就用 <paramref name="factory"/> 建并存入。</summary>
    /// <typeparam name="T">值类型。</typeparam>
    /// <param name="key">键。</param>
    /// <param name="factory">建值。</param>
    /// <param name="tags">标签。</param>
    /// <param name="ttl">存活时间；<see langword="null"/> 用默认。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>值。</returns>
    ValueTask<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, ValueTask<T>> factory, IReadOnlyList<string> tags, TimeSpan? ttl = null, CancellationToken cancellationToken = default);

    /// <summary>按键删除。</summary>
    /// <param name="key">键。</param>
    void Remove(string key);

    /// <summary>删掉带某个标签的全部条目。</summary>
    /// <param name="tag">标签。</param>
    void RemoveByTag(string tag);

    /// <summary>清空。</summary>
    void Clear();

    /// <summary>条目数（诊断）。</summary>
    int Count { get; }
}
