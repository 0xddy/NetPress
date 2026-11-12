using System.Security.Claims;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Routing;

/// <summary>附件入口继承父内容的可见性，文件访问由媒体服务负责。</summary>
internal sealed class AttachmentPageAccess(IContentStore contents, IMediaLibrary? media = null, IContentAuthorizer? authorizer = null) : IAttachmentPageAccess
{
    public async Task<AttachmentPage?> FindAsync(long id, ClaimsPrincipal visitor, CancellationToken cancellationToken = default)
    {
        if (media is null || await media.GetAsync(id, cancellationToken) is not { } attachment)
            return null;

        if (attachment.AttachedTo is not { } parentId || await contents.GetAsync(parentId, cancellationToken) is not { } parent || parent.IsPublished)
            return new AttachmentPage(attachment, ContentStatus.Published);

        if (parent.Status == ContentStatus.Trashed || authorizer is null || !visitor.Identities.Any(static identity => identity.IsAuthenticated))
            return null;

        var operation = parent.Status == ContentStatus.Private ? ContentOperation.Read : ContentOperation.Edit;
        return await authorizer.CanAsync(visitor, operation, parent, cancellationToken) ? new AttachmentPage(attachment, parent.Status) : null;
    }
}
