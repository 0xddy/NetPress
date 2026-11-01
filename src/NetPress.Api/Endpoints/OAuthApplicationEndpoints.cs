using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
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
        group.MapGet("/applications", ListAsync).WithName("ListOAuthApplications").WithSummary(I18n.Mark("列出已登记的 OAuth 应用"));
        group.MapPost("/applications", CreateAsync).WithName("CreateOAuthApplication").WithSummary(I18n.Mark("登记 OAuth 公共客户端"));
        group.MapDelete("/applications/{clientId}", DeleteAsync).WithName("DeleteOAuthApplication").WithSummary(I18n.Mark("删除 OAuth 应用及其令牌与授权"));
        group.MapGet("/grants", ListGrantsAsync).WithName("ListOAuthGrants").WithSummary(I18n.Mark("列出当前用户有效的 OAuth 授权"));
        group.MapDelete("/grants/{id}", RevokeGrantAsync).WithName("RevokeOAuthGrant").WithSummary(I18n.Mark("撤销当前用户的一项 OAuth 授权"));
    }

    private static async Task<IResult> ListAsync(IOAuthApplicationService applications, CancellationToken cancellationToken)
    {
        var response = new OAuthApplicationsResponse { Items = await applications.ListAsync(cancellationToken) };
        return Results.Json(response, OAuthApplicationJsonContext.Default.OAuthApplicationsResponse);
    }

    private static async Task<IResult> CreateAsync(HttpContext http, [FromBody] JsonElement body, IOAuthApplicationService applications, ITranslator translator, CancellationToken cancellationToken)
    {
        var request = body.Deserialize(OAuthApplicationJsonContext.Default.OAuthApplicationCreateRequest);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Problems.BadRequest(translator, translator["请输入应用名称"]);
        }

        if (request.RedirectUris is not { Length: > 0 })
        {
            return Problems.BadRequest(translator, translator["请输入回调地址"]);
        }

        if (request.Scopes is null)
        {
            return Problems.BadRequest(translator, translator["能力范围必须为数组"]);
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

    private static async Task<IResult> DeleteAsync(string clientId, IOAuthApplicationService applications, ITranslator translator, CancellationToken cancellationToken) =>
        await applications.DeleteAsync(clientId, cancellationToken) ? Results.NoContent() : Problems.NotFound(translator, translator["OAuth 应用不存在"]);

    private static async Task<IResult> ListGrantsAsync(IOAuthApplicationService applications, CancellationToken cancellationToken)
    {
        var response = new OAuthGrantsResponse { Items = await applications.ListGrantsAsync(cancellationToken) };
        return Results.Json(response, OAuthApplicationJsonContext.Default.OAuthGrantsResponse);
    }

    private static async Task<IResult> RevokeGrantAsync(string id, IOAuthApplicationService applications, ITranslator translator, CancellationToken cancellationToken) =>
        await applications.RevokeGrantAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound(translator, translator["OAuth 授权不存在"]);

    private static async ValueTask<object?> HandleOAuthExceptionAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (UnauthorizedAccessException ex)
        {
            var translator = context.HttpContext.RequestServices.GetRequiredService<ITranslator>();
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: translator["没有权限"], detail: ex.Message);
        }
    }
}
