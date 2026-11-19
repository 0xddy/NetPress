using System.Security.Claims;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Services;

internal static class CommentContentAccess
{
    internal static async ValueTask<bool> CanViewAsync(Content content, ContentTypeDefinition? type, ClaimsPrincipal principal,
        IContentAuthorizer authorizer, CancellationToken cancellationToken) =>
        type?.IsPublic == true && (content.IsPublished || content.Status == ContentStatus.Private &&
            await authorizer.CanAsync(principal, ContentOperation.Read, content, cancellationToken));
}
