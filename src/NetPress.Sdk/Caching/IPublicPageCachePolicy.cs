using Microsoft.AspNetCore.Http;

namespace NetPress.Caching;

/// <summary>匿名页面的缓存有效期与输出分区。同一站点的多个节点应对相同输入给出相同分区。</summary>
/// <param name="Lifetime">允许共享正文的最长时间。非正值禁止本次共享。</param>
/// <param name="Partition">同一路径存在不同公开输出时使用的稳定标识。</param>
public sealed record PublicPageCacheRule(TimeSpan Lifetime, string Partition = "")
{
    /// <summary>选择 Shell 中具名的 <c>IOutputCacheStore</c>。空值沿用默认存储。不同有效规则指定不同键时绕过缓存。</summary>
    public string? StoreKey { get; init; }

    /// <summary>本分区已处理的公开 Cookie 名称。未声明的 Cookie 使请求绕过共享缓存。</summary>
    public IReadOnlyList<string> PublicCookies { get; init; } = [];

    /// <summary>本分区使用的请求头，用于向下游缓存声明 Vary。</summary>
    public IReadOnlyList<string> VaryByHeaders { get; init; } = [];

    /// <summary>普通文案编辑后，允许在条目原有有效期内使用旧输出。访问条件或其它公开依赖发生变化时立即失效。</summary>
    public bool KeepDuringEditorialChanges { get; init; }

    /// <summary>条目过期或普通编辑后的后台静默刷新（SWR）宽限时长；非正值表示不启用或沿用默认策略。</summary>
    public TimeSpan StaleWhileRevalidate { get; init; }

    /// <summary>策略附带的依赖标签，随条目一起写入输出缓存与入口极速缓存，便于按策略统一清理。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>公开只读数据使用的缓存区域，扩展可用自己的区域名。</summary>
public static class PublicReadAreas
{
    /// <summary>未加入写事务的公开查询结果。</summary>
    public const string Query = "query";

    /// <summary>明确允许共享的 HTTP API 响应。</summary>
    public const string Rest = "rest";

    /// <summary>模板显式声明的公开输出片段。</summary>
    public const string Fragment = "fragment";
}

/// <summary>为公开读取选择有效期、分区与输出存储。多个策略按页面缓存的规则组合。</summary>
public interface IPublicReadCachePolicy
{
    /// <summary>选择指定区域的公开读取。返回空表示该策略不参与。</summary>
    ValueTask<PublicPageCacheRule?> EvaluateAsync(string area, HttpContext http, CancellationToken cancellationToken = default);
}

/// <summary>为主题渲染选择可共享的匿名页面。宿主按服务注册顺序求值，合并分区并取最短有效期。</summary>
public interface IPublicPageCachePolicy
{
    /// <summary>提供本次请求的缓存规则。返回空表示该策略不选择此请求。身份、响应可见性及内容版本仍由宿主核查。</summary>
    /// <param name="http">当前匿名请求。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>适用于本请求的规则。</returns>
    ValueTask<PublicPageCacheRule?> EvaluateAsync(HttpContext http, CancellationToken cancellationToken = default);

    /// <summary>声明本策略当前正在使用的具名 <c>IOutputCacheStore</c> 键集合；返回 <see langword="null"/> 表示无法静态确定，失效时回退遍历全部已配置存储，返回空集合表示仅使用默认存储。</summary>
    /// <returns>正在使用的具名存储键集合，或 <see langword="null"/>。</returns>
    IReadOnlyCollection<string>? GetActiveStoreKeys() => null;
}

/// <summary>打开显式声明的公开只读结果，或清理本站某组结果。</summary>
public interface IPublicReadCache
{
    /// <summary>用能唯一表示只读输入的业务键打开条目。没有适用策略时返回空，调用者直接回源。</summary>
    ValueTask<IPublicReadEntry?> OpenAsync(string area, string key, string? group = null, CancellationToken cancellationToken = default);

    /// <summary>切换指定存储中本站某组的版本。空存储键表示默认存储，失败向调用方报告。</summary>
    ValueTask InvalidateGroupAsync(string area, string group, string? storeKey, CancellationToken cancellationToken = default);
}

/// <summary>绑定来源版本和分区的公开缓存条目。</summary>
public interface IPublicReadEntry
{
    /// <summary>已经计入此条目分区的请求头，可用于声明下游 Vary。</summary>
    IReadOnlyList<string> VaryByHeaders { get; }

    /// <summary>读取已存字节。未命中或后端不可用时返回空。</summary>
    ValueTask<byte[]?> ReadAsync(CancellationToken cancellationToken);

    /// <summary>来源版本仍一致时保存成功产生的公开结果。</summary>
    ValueTask WriteAsync(byte[] value, CancellationToken cancellationToken);
}
