using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>预览与绑定字段选择共用的内容上下文；先授权，再合并仅用于本次请求的未保存值。</summary>
internal static class BlockPreviewContext
{
    internal static async Task<(IReadOnlyDictionary<string, object?> Context, IResult? Error)> ReadAsync(HttpContext http, BlockRenderContextRequest? request, CancellationToken cancellationToken)
    {
        var context = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (request is null)
        {
            return (context, null);
        }

        var services = http.RequestServices;
        if (request.TemplateSlug is { Length: > 0 })
            context["templateSlug"] = request.TemplateSlug;
        var authorizer = services.GetRequiredService<IContentAuthorizer>();
        var types = services.GetRequiredService<IContentTypeRegistry>();
        Content? content = null;
        if (request.ContentId is { } id)
        {
            content = await services.GetRequiredService<IContentStore>().GetAsync(id, cancellationToken);
            if (content is null || (request.ContentType is { Length: > 0 } requestedType && content.Type != requestedType))
            {
                return (context, Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id));
            }

            if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
            {
                return (context, CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, ContentOperation.Edit, content.Type, content)));
            }
        }
        else if (request.ContentType is { Length: > 0 } type)
        {
            if (types.Find(type) is null)
            {
                return (context, Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type));
            }

            if (!await authorizer.CanCreateAsync(http.User, type, cancellationToken))
            {
                return (context, CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, ContentOperation.Create, type, null)));
            }

            var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
            content = new Content
            {
                Id = 0,
                Uid = Guid.Empty,
                Type = type,
                Status = ContentStatus.Draft,
                Slug = "",
                Title = "",
                Locale = System.Globalization.CultureInfo.CurrentUICulture.Name,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 0,
                AuthorId = http.User.GetUserId(),
            };
        }
        else if (request.Draft is not null)
        {
            return (context, Problems.BadRequest("BlockPreviewContext.AContentTypeIsRequired", ["context.contentType"]));
        }

        if (content is not null)
        {
            if (request.Draft is { } draft)
            {
                if (draft.AuthorId is { } requestedAuthor && requestedAuthor != content.AuthorId && !http.User.IsSystem())
                {
                    var definition = types.Find(content.Type);
                    var required = Capabilities.Content(definition?.CapabilityType ?? content.Type, Capabilities.EditOthers);
                    if (!await services.GetRequiredService<ICapabilityChecker>().HasAsync(http.User, required, cancellationToken))
                        return (context, CapabilityEndpointExtensions.Forbidden([required]));
                }
                var sanitizedBody = draft.Body is { } draftBody
                    ? services.GetService<IBlockSanitizer>()?.Sanitize(draftBody, new SanitizeContext(false) { AllowCustomCss = true, DropUnsafeUrls = true }) ?? draftBody
                    : content.Body;
                var featuredMediaId = draft.HasFeaturedMediaId ? draft.FeaturedMediaId : content.FeaturedMediaId;
                var featuredImageUrl = draft.HasFeaturedImageUrl
                    ? (string.IsNullOrWhiteSpace(draft.FeaturedImageUrl) ? null : draft.FeaturedImageUrl.Trim())
                    : content.FeaturedImageUrl;
                var featuredImageAlt = draft.HasFeaturedImageAlt
                    ? (string.IsNullOrWhiteSpace(draft.FeaturedImageAlt) ? null : draft.FeaturedImageAlt.Trim())
                    : content.FeaturedImageAlt;
                if (draft.HasFeaturedMediaId && draft.FeaturedMediaId is > 0 && !draft.HasFeaturedImageUrl)
                {
                    featuredImageUrl = null;
                    featuredImageAlt = null;
                }
                else if (draft.HasFeaturedImageUrl && featuredImageUrl is not null && !draft.HasFeaturedMediaId)
                {
                    featuredMediaId = null;
                }
                if (featuredImageUrl is null)
                {
                    featuredImageAlt = null;
                }
                content = content with
                {
                    Title = draft.Title,
                    AuthorId = draft.AuthorId ?? content.AuthorId,
                    Excerpt = draft.Excerpt,
                    Fields = draft.Fields,
                    Body = sanitizedBody,
                    PublishedAt = draft.HasPublishedAt ? draft.PublishedAt : content.PublishedAt,
                    ParentId = draft.HasParentId ? draft.ParentId : content.ParentId,
                    FeaturedMediaId = featuredMediaId,
                    FeaturedImageUrl = featuredImageUrl,
                    FeaturedImageAlt = featuredImageAlt,
                    Terms = draft.Terms ?? content.Terms,
                };
            }

            context[BlockContextKeys.ContentId] = content.Id;
            context[BlockContextKeys.ContentType] = content.Type;
            context[BlockContextKeys.ContentRef] = content.Ref;
            context[BlockContextKeys.Content] = content;
        }

        return (context, null);
    }
}
