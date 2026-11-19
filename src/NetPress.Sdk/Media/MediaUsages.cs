using System.Security.Claims;

namespace NetPress.Media;

/// <summary>附件在当前版本内容中的引用。区块位置从 1 起，嵌套位置以点分隔。</summary>
/// <param name="Id">内容 ID。</param>
/// <param name="Type">内容类型。</param>
/// <param name="Title">标题。</param>
/// <param name="Featured">是否为特色图片。</param>
/// <param name="Fields">使用附件的字段名。</param>
/// <param name="Blocks">引用附件的区块位置。</param>
public sealed record MediaContentUsage(long Id, string Type, string Title, bool Featured, IReadOnlyList<string> Fields, IReadOnlyList<string> Blocks);

/// <summary>按内容 ID 升序返回当前用户可以编辑的引用。</summary>
/// <param name="Items">本页引用。</param>
/// <param name="NextAfter">还有匹配时为本页最后一个内容 ID。</param>
public sealed record MediaUsagePage(IReadOnlyList<MediaContentUsage> Items, long? NextAfter);

/// <summary>在附件详情中按需查询引用，包含已有内容与注册的插件字段。</summary>
public interface IMediaUsageQuery
{
    /// <summary>按附件与内容编辑权限查询。不存在或当前用户不能编辑附件时返回空页。</summary>
    Task<MediaUsagePage> FindAsync(long mediaId, ClaimsPrincipal user, long after = 0, int limit = 20, CancellationToken cancellationToken = default);
}
