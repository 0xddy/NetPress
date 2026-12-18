using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Rendering;
using NetPress.Sites;
using NetPress.Users;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>OAuth 协议端点与用户同意页面。</summary>
internal sealed class OAuthEndpoints : IShellEndpointContributor
{
    private const string ServerScheme = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;

    public int Order => -100;

    public void Map(IEndpointRouteBuilder endpoints, ShellBuildContext context)
    {
        endpoints.MapGet("/connect/authorize", AuthorizeAsync).ExcludeFromDescription();
        endpoints.MapPost("/connect/authorize", AuthorizeAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost("/connect/token", ExchangeAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapGet("/.well-known/oauth-protected-resource", (ISiteInfo site, ICapabilityRegistry capabilities) =>
            Results.Json(new ProtectedResourceMetadata(
                OAuthServices.Resource(site), [OAuthServices.Resource(site)],
                [.. capabilities.All.Select(static capability => capability.Name)], ["header"]),
                OAuthJsonContext.Default.ProtectedResourceMetadata)).ExcludeFromDescription();
    }

    private static async Task<IResult> AuthorizeAsync(
        HttpContext http,
        IOpenIddictApplicationManager applications,
        IOpenIddictAuthorizationManager authorizations,
        NetPressDbContext db,
        TimeProvider time,
        IOptions<IdentityOptions> identityOptions,
        ICapabilityChecker checker,
        ICapabilityRegistry capabilities,
        ISiteInfo site,
        IPageRenderer renderer,
        IAntiforgery antiforgery,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("缺少 OAuth 请求"); // i18n: ignore — 服务状态诊断。
        if (request.MaxAge is not null || request.GetPromptValues().Any(prompt => prompt is not (PromptValues.Consent or PromptValues.None)))
        {
            return Error(Errors.InvalidRequest, translator["OAuth.ThisEndpointSupportsTheConsentAndNonePromptValues"].Value);
        }

        var login = await http.AuthenticateAsync(NetPressAuthentication.CookieScheme);
        if (!login.Succeeded)
        {
            return request.HasPromptValue(PromptValues.None)
                ? Error(Errors.LoginRequired, translator["Ability.PleaseLogIn"].Value)
                : Results.Challenge(new AuthenticationProperties { RedirectUri = http.Request.PathBase + http.Request.Path + http.Request.QueryString },
                    [NetPressAuthentication.CookieScheme]);
        }

        var scopes = request.GetScopes();
        if (!await checker.HasAllAsync(login.Principal!, scopes, cancellationToken))
        {
            return Error(Errors.AccessDenied, translator["OAuth.YouDoNotHavePermissionToGrantTheRequestedCapabilities"].Value);
        }

        if (request.HasPromptValue(PromptValues.None))
        {
            return Error(Errors.ConsentRequired, translator["OAuth.UserConsentIsRequiredForApplicationAccess"].Value);
        }

        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken)
            ?? throw new InvalidOperationException("已验证的 OAuth 应用不存在"); // i18n: ignore — 服务状态诊断。
        if (HttpMethods.IsGet(http.Request.Method))
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            await renderer.RenderPageAsync(http, "account-authorize", new Dictionary<string, object?>
            {
                ["application_name"] = await applications.GetDisplayNameAsync(application, cancellationToken),
                ["user_name"] = login.Principal!.Identity!.Name,
                ["action"] = http.Request.PathBase + http.Request.Path + http.Request.QueryString,
                ["parameters"] = request.GetParameters().Select(static parameter => new Dictionary<string, object?>
                {
                    ["name"] = parameter.Key,
                    ["value"] = parameter.Value.ToString(),
                }).ToArray(),
                ["scopes"] = scopes.Select(scope => capabilities.GetDescription(scope, translator)).ToArray(),
            }, StatusCodes.Status200OK, cancellationToken);
            return Results.Empty;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest(translator["AccountPages.TheFormHasExpiredPleaseTryAgain"].Value);
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        if (form["decision"] != "allow")
        {
            return Error(Errors.AccessDenied, translator["OAuth.TheUserDeniedAuthorization"].Value);
        }

        var stampClaimType = identityOptions.Value.ClaimsIdentity.SecurityStampClaimType;
        var expectedStamp = login.Principal!.FindFirstValue(stampClaimType);
        var account = login.Principal!.GetUserId() is { } loginUserId
            ? await db.Users.AsNoTracking()
                .Where(u => u.Id == loginUserId)
                .Select(static u => new { u.Id, u.UserName, u.SecurityStamp, u.LockoutEnd })
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        if (account is null
            || UserLockout.IsActive(account.LockoutEnd, time.GetUtcNow())
            || expectedStamp is null
            || !string.Equals(expectedStamp, account.SecurityStamp, StringComparison.Ordinal))
        {
            return Error(Errors.AccessDenied, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
        }

        var subject = account.Id.ToString(CultureInfo.InvariantCulture);
        var identity = new ClaimsIdentity("OAuth", NetPressClaims.UserName, ClaimTypes.Role);
        identity.SetClaim(Claims.Subject, subject);
        identity.SetClaim(NetPressClaims.UserId, subject);
        identity.SetClaim(NetPressClaims.UserName, account.UserName);
        identity.SetClaim(NetPressClaims.OAuthClientId, request.ClientId);
        identity.SetClaim(OAuthIdentity.StampClaim, account.SecurityStamp);
        identity.SetScopes(scopes);
        identity.SetResources(OAuthServices.Resource(site));
        var authorization = await authorizations.CreateAsync(identity,
            subject, (await applications.GetIdAsync(application, cancellationToken))!,
            AuthorizationTypes.Permanent, scopes, cancellationToken);
        identity.SetAuthorizationId(await authorizations.GetIdAsync(authorization, cancellationToken));
        identity.SetDestinations(static _ => [Destinations.AccessToken]);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: ServerScheme);
    }

    private static async Task<IResult> ExchangeAsync(HttpContext http, NetPressDbContext db, TimeProvider time, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var result = await http.AuthenticateAsync(ServerScheme);
        if (result.Principal is null || await OAuthIdentity.LoadAsync(result.Principal, db, time, cancellationToken) is null)
        {
            return Error(Errors.InvalidGrant, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
        }

        return Results.SignIn(result.Principal, authenticationScheme: ServerScheme);
    }

    private static IResult Error(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }), [ServerScheme]);
}

internal sealed record ProtectedResourceMetadata(string Resource, string[] AuthorizationServers, string[] ScopesSupported, string[] BearerMethodsSupported);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ProtectedResourceMetadata))]
internal sealed partial class OAuthJsonContext : JsonSerializerContext;
