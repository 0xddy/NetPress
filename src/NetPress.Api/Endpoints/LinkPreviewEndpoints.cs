using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

internal static class LinkPreviewEndpoints
{
    internal static void Map(RouteGroupBuilder api) =>
        api.MapPost("/link-preview", PreviewAsync).WithName("GetLinkPreview").WithTags("区块"); // i18n: ignore

    private static async Task<IResult> PreviewAsync(LinkPreviewRequest body, HttpContext http, ICapabilityChecker checker,
        IContentTypeRegistry types, LinkPreviewReader reader, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
            return CapabilityEndpointExtensions.Unauthenticated();

        var capabilities = await checker.CapabilitiesAsync(http.User, cancellationToken);
        if (!types.All.Any(type => type.ShowInAdmin &&
            capabilities.Contains(Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit))))
        {
            return CapabilityEndpointExtensions.Forbidden([]);
        }

        http.Response.Headers.CacheControl = "private, no-store";
        if (!LinkPreviewReader.TryAddress(body.Url, out var address))
            return Problems.BadRequest("Embed.InvalidURL", ["url"]);

        var details = await reader.ReadAsync(address, cancellationToken);
        return details is null ? Results.NotFound() : Results.Ok(details);
    }
}
