using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>OAuth 应用登记与当前用户授权管理的 REST 端点。</summary>
public static class OAuthApplicationEndpoints
{
    /// <summary>映射需要登录的 OAuth 管理端点。</summary>
    /// <param name="api">API 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/oauth")
            .RequireAuthorization()
            .AddEndpointFilter(HandleOAuthExceptionAsync)
            .WithTags("OAuth");
        group.MapGet("/applications", ListAsync).WithName("ListOAuthApplications").WithSummary(I18n.Mark("OAuthApplication.ListRegisteredOAuthApplications"));
        group.MapPost("/applications", CreateAsync).WithName("CreateOAuthApplication").WithSummary(I18n.Mark("OAuthApplication.RegisterAnOAuthPublicClient"));
        group.MapDelete("/applications/{clientId}", DeleteAsync).WithName("DeleteOAuthApplication").WithSummary(I18n.Mark("OAuthApplication.DeleteAnOAuthApplicationAndItsTokensAndAuthorizations"));
        group.MapGet("/grants", ListGrantsAsync).WithName("ListOAuthGrants").WithSummary(I18n.Mark("OAuthApplication.ListTheCurrentUserSActiveOAuthGrants"));
        group.MapDelete("/grants/{id}", RevokeGrantAsync).WithName("RevokeOAuthGrant").WithSummary(I18n.Mark("OAuthApplication.RevokeAnOAuthGrantForTheCurrentUser"));
    }

    private static async Task<IResult> ListAsync(IOAuthApplicationService applications, CancellationToken cancellationToken)
    {
        var response = new OAuthApplicationsResponse { Items = await applications.ListAsync(cancellationToken) };
        return Results.Json(response, OAuthApplicationJsonContext.Default.OAuthApplicationsResponse);
    }

    private static async Task<IResult> CreateAsync(HttpContext http, [FromBody] JsonElement body, IOAuthApplicationService applications, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var request = body.Deserialize(OAuthApplicationJsonContext.Default.OAuthApplicationCreateRequest);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Problems.BadRequest("OAuthApplication.EnterAnApplicationName");
        }

        if (request.RedirectUris is not { Length: > 0 })
        {
            return Problems.BadRequest("OAuthApplication.EnterARedirectURI");
        }

        if (request.Scopes is null)
        {
            return Problems.BadRequest("OAuth.ScopesMustBeArray");
        }

        var application = await applications.CreateAsync(new OAuthApplicationDraft
        {
            Name = request.Name,
            RedirectUris = request.RedirectUris,
            Scopes = request.Scopes,
        }, cancellationToken);
        http.Response.Headers.Location = $"/api/v1/oauth/applications/{Uri.EscapeDataString(application.ClientId)}";
        return Results.Json(application, OAuthApplicationJsonContext.Default.OAuthApplication, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> DeleteAsync(string clientId, IOAuthApplicationService applications, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await applications.DeleteAsync(clientId, cancellationToken) ? Results.NoContent() : Problems.NotFound("OAuthApplication.OAuthApplicationNotFound");

    private static async Task<IResult> ListGrantsAsync(IOAuthApplicationService applications, CancellationToken cancellationToken)
    {
        var response = new OAuthGrantsResponse { Items = await applications.ListGrantsAsync(cancellationToken) };
        return Results.Json(response, OAuthApplicationJsonContext.Default.OAuthGrantsResponse);
    }

    private static async Task<IResult> RevokeGrantAsync(string id, IOAuthApplicationService applications, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await applications.RevokeGrantAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound("OAuthApplication.OAuthAuthorizationNotFound");

    private static async ValueTask<object?> HandleOAuthExceptionAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (UnauthorizedAccessException ex)
        {
            var translator = context.HttpContext.RequestServices.GetRequiredService<IStringLocalizer>();
            return Problems.Detail(StatusCodes.Status403Forbidden, "Ability.NoPermission", ex.Message);
        }
    }
}
