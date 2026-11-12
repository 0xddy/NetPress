using System.Security.Claims;

namespace NetPress.Media;

/// <summary>可访问的附件及其父内容的有效状态。</summary>
/// <param name="File">媒体文件信息。</param>
/// <param name="ParentStatus">父内容状态。独立附件按已发布处理。</param>
public sealed record AttachmentPage(MediaItem File, string ParentStatus);

/// <summary>在附件页与关联公开入口之间共享父内容访问规则。</summary>
public interface IAttachmentPageAccess
{
    /// <summary>读取访客有权访问的附件。附件页开关由调用方按入口处理。</summary>
    Task<AttachmentPage?> FindAsync(long id, ClaimsPrincipal visitor, CancellationToken cancellationToken = default);
}
