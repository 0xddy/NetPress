using NetPress.Contents;

namespace NetPress.Routing;

/// <summary>固定链接路由器可选的批量解析能力，用于站点地图、订阅等批量场景避免 <c>%category%</c> 与 <c>%author%</c> 逐条查库。</summary>
public interface IBatchPermalinkRouter : IPermalinkRouter
{
    /// <summary>按与 <see cref="IPermalinkRouter.PermalinkFor(Content)"/> 相同的规则批量生成多条内容的固定链接，返回列表与输入顺序一一对应。</summary>
    /// <param name="items">内容列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>与 <paramref name="items"/> 等长的固定链接列表；无法生成的位置为 <see langword="null"/>。</returns>
    Task<IReadOnlyList<string?>> PermalinkForBatchAsync(IReadOnlyList<Content> items, CancellationToken cancellationToken = default);
}
