using System.Collections.Immutable;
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
        // RFC 9728 / MCP 资源元数据仅公开业务资源范围，不包含协议级 offline_access。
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
        NetPressIdentityOptions identitySettings,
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
        var prompts = request.GetPromptValues();
        if (request.MaxAge is not null
            || prompts.Any(static prompt => prompt is not (PromptValues.Consent or PromptValues.None))
            || (request.HasPromptValue(PromptValues.None) && request.HasPromptValue(PromptValues.Consent)))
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

        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken)
            ?? throw new InvalidOperationException("已验证的 OAuth 应用不存在"); // i18n: ignore — 服务状态诊断。

        var scopes = request.GetScopes();
        var requestsOfflineAccess = scopes.Contains(Scopes.OfflineAccess, StringComparer.Ordinal);
        if (requestsOfflineAccess && !await applications.HasPermissionAsync(application, Permissions.GrantTypes.RefreshToken, cancellationToken))
        {
            return Error(Errors.InvalidScope, translator["OAuth.OfflineAccessIsNotAllowedForThisApplication"].Value);
        }

        var capabilityScopes = OAuthScopes.FilterCapabilityScopes(scopes);
        if (!await checker.HasAllAsync(login.Principal!, capabilityScopes, cancellationToken))
        {
            return Error(Errors.AccessDenied, translator["OAuth.YouDoNotHavePermissionToGrantTheRequestedCapabilities"].Value);
        }

        var applicationId = (await applications.GetIdAsync(application, cancellationToken))!;
        var applicationType = await applications.GetApplicationTypeAsync(application, cancellationToken);
        var consentType = await applications.GetConsentTypeAsync(application, cancellationToken);
        var canReuseConsent = string.Equals(applicationType, ApplicationTypes.Web, StringComparison.Ordinal)
            && string.Equals(consentType, ConsentTypes.Explicit, StringComparison.Ordinal)
            && !request.HasPromptValue(PromptValues.Consent);

        if (canReuseConsent && HttpMethods.IsGet(http.Request.Method))
        {
            var verified = await LoadVerifiedAccountAsync(login.Principal!, db, time, identityOptions, cancellationToken);
            if (verified is null)
            {
                return Error(Errors.AccessDenied, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
            }

            var reusableAuthorizationId = await FindCoveringAuthorizationIdAsync(
                authorizations,
                verified.Id.ToString(CultureInfo.InvariantCulture),
                applicationId,
                scopes,
                requestsOfflineAccess ? identitySettings.OAuthRefreshAbsoluteLifetime : null,
                time,
                cancellationToken);
            if (reusableAuthorizationId is not null)
            {
                var reusedIdentity = CreateAuthorizedIdentity(verified, request.ClientId!, scopes, site, reusableAuthorizationId);
                return Results.SignIn(new ClaimsPrincipal(reusedIdentity), authenticationScheme: ServerScheme);
            }
        }

        if (request.HasPromptValue(PromptValues.None))
        {
            return Error(Errors.ConsentRequired, translator["OAuth.UserConsentIsRequiredForApplicationAccess"].Value);
        }

        if (HttpMethods.IsGet(http.Request.Method))
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            var scopeDescriptions = new List<string>(capabilityScopes.Length + 2)
            {
                translator["OAuth.ReadYourBasicAccountProfile"].Value,
            };
            if (requestsOfflineAccess)
            {
                scopeDescriptions.Add(translator["OAuth.KeepAccessOffline"].Value);
            }

            foreach (var scope in capabilityScopes)
            {
                scopeDescriptions.Add(capabilities.GetDescription(scope, translator));
            }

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
                ["offline_access"] = requestsOfflineAccess,
                ["scopes"] = scopeDescriptions.ToArray(),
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

        var account = await LoadVerifiedAccountAsync(login.Principal!, db, time, identityOptions, cancellationToken);
        if (account is null)
        {
            return Error(Errors.AccessDenied, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
        }

        // 显式同意（含扩大 Scope 或首次申请 offline_access）始终创建新授权记录，
        // 严禁原地扩大旧 Authorization 导致历史刷新令牌自动继承新增权限。
        var subject = account.Id.ToString(CultureInfo.InvariantCulture);
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = applicationId,
            CreationDate = time.GetUtcNow(),
            Status = Statuses.Valid,
            Subject = subject,
            Type = AuthorizationTypes.Permanent,
        };
        descriptor.Scopes.UnionWith(scopes);
        var authorization = await authorizations.CreateAsync(descriptor, cancellationToken);
        var authorizationId = (await authorizations.GetIdAsync(authorization, cancellationToken))!;
        var identity = CreateAuthorizedIdentity(account, request.ClientId!, scopes, site, authorizationId);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: ServerScheme);
    }

    private static async Task<IResult> ExchangeAsync(
        HttpContext http,
        IOpenIddictAuthorizationManager authorizations,
        NetPressDbContext db,
        NetPressIdentityOptions identitySettings,
        TimeProvider time,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("缺少 OAuth 请求"); // i18n: ignore — 服务状态诊断。
        var result = await http.AuthenticateAsync(ServerScheme);
        if (result.Principal is null || await OAuthIdentity.LoadAsync(result.Principal, db, time, cancellationToken) is not { } account)
        {
            return Error(Errors.InvalidGrant, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
        }

        if (request.IsRefreshTokenGrantType()
            && identitySettings.OAuthRefreshAbsoluteLifetime is { } maxLifetime
            && maxLifetime > TimeSpan.Zero)
        {
            var authorizationId = result.Principal.GetAuthorizationId();
            var authorization = string.IsNullOrEmpty(authorizationId)
                ? null
                : await authorizations.FindByIdAsync(authorizationId, cancellationToken);
            if (authorization is null)
            {
                return Error(Errors.InvalidGrant, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
            }

            var createdAt = await authorizations.GetCreationDateAsync(authorization, cancellationToken);
            if (createdAt is not { } created || time.GetUtcNow() - created >= maxLifetime)
            {
                return Error(Errors.InvalidGrant, translator["OAuth.AuthorizationHasReachedMaximumLifetimePleaseAuthorizeAgain"].Value);
            }
        }

        if (result.Principal.Identity is ClaimsIdentity identity)
        {
            // AuthenticateAsync 会触发 RoleClaimsTransformation 附加角色与 np:roles-loaded 标记；
            // 签发令牌前必须剥离运行期角色与加载标记，确保后续请求始终从当前角色实时计算 IsInRole 与能力。
            foreach (var runtimeClaim in identity.Claims
                .Where(c => c.Type == identity.RoleClaimType
                    || c.Type == ClaimTypes.Role
                    || c.Type == RoleClaimsTransformation.LoadedMarker
                    || c.Type == NetPressClaims.TokenScopes)
                .ToList())
            {
                identity.RemoveClaim(runtimeClaim);
            }

            identity.SetClaim(NetPressClaims.UserName, account.UserName);
            // 按 RFC 6749 §6，不覆盖共同主体的 Scope：由 OpenIddict 的 PrepareAccessTokenPrincipal 仅收窄本次访问令牌，
            // 同时保留原刷新令牌完整授权范围（包括客户端收窄请求未重复携带 offline_access 时仍正常轮换 RT）。
            identity.SetDestinations(static claim =>
                claim.Type is ClaimTypes.Role or RoleClaimsTransformation.LoadedMarker or NetPressClaims.TokenScopes
                    ? []
                    : [Destinations.AccessToken]);
        }

        return Results.SignIn(result.Principal, authenticationScheme: ServerScheme);
    }

    private static async Task<VerifiedAccount?> LoadVerifiedAccountAsync(
        ClaimsPrincipal principal,
        NetPressDbContext db,
        TimeProvider time,
        IOptions<IdentityOptions> identityOptions,
        CancellationToken cancellationToken)
    {
        var stampClaimType = identityOptions.Value.ClaimsIdentity.SecurityStampClaimType;
        var expectedStamp = principal.FindFirstValue(stampClaimType);
        if (expectedStamp is null || principal.GetUserId() is not { } loginUserId)
        {
            return null;
        }

        var account = await db.Users.AsNoTracking()
            .Where(u => u.Id == loginUserId)
            .Select(static u => new VerifiedAccount(u.Id, u.UserName, u.SecurityStamp, u.LockoutEnd))
            .SingleOrDefaultAsync(cancellationToken);
        if (account is null
            || UserLockout.IsActive(account.LockoutEnd, time.GetUtcNow())
            || !string.Equals(expectedStamp, account.SecurityStamp, StringComparison.Ordinal))
        {
            return null;
        }

        return account;
    }

    private static async Task<string?> FindCoveringAuthorizationIdAsync(
        IOpenIddictAuthorizationManager authorizations,
        string subject,
        string applicationId,
        ImmutableArray<string> requestedScopes,
        TimeSpan? refreshAbsoluteLifetime,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        string? bestId = null;
        var bestExtraScopes = int.MaxValue;
        DateTimeOffset? bestCreated = null;
        var enforceAbsoluteLifetime = refreshAbsoluteLifetime is { } maxLifetime && maxLifetime > TimeSpan.Zero;
        var now = time.GetUtcNow();

        await foreach (var existing in authorizations.FindAsync(
            subject: subject,
            client: applicationId,
            status: Statuses.Valid,
            type: AuthorizationTypes.Permanent,
            scopes: requestedScopes,
            cancellationToken: cancellationToken))
        {
            var granted = await authorizations.GetScopesAsync(existing, cancellationToken);
            if (!requestedScopes.All(scope => granted.Contains(scope, StringComparer.Ordinal)))
            {
                continue;
            }

            var created = await authorizations.GetCreationDateAsync(existing, cancellationToken);
            if (enforceAbsoluteLifetime && (created is null || now - created.Value >= refreshAbsoluteLifetime!.Value))
            {
                continue;
            }

            var id = await authorizations.GetIdAsync(existing, cancellationToken);
            if (id is null)
            {
                continue;
            }

            var extraScopes = granted.Length - requestedScopes.Length;
            if (bestId is null
                || extraScopes < bestExtraScopes
                || (extraScopes == bestExtraScopes && created > bestCreated))
            {
                bestId = id;
                bestExtraScopes = extraScopes;
                bestCreated = created;
            }
        }

        return bestId;
    }

    private static ClaimsIdentity CreateAuthorizedIdentity(
        VerifiedAccount account,
        string clientId,
        ImmutableArray<string> scopes,
        ISiteInfo site,
        string authorizationId)
    {
        var subject = account.Id.ToString(CultureInfo.InvariantCulture);
        var identity = new ClaimsIdentity("OAuth", NetPressClaims.UserName, ClaimTypes.Role);
        identity.SetClaim(Claims.Subject, subject);
        identity.SetClaim(NetPressClaims.UserId, subject);
        identity.SetClaim(NetPressClaims.UserName, account.UserName);
        identity.SetClaim(NetPressClaims.OAuthClientId, clientId);
        identity.SetClaim(OAuthIdentity.StampClaim, account.SecurityStamp);
        identity.SetScopes(scopes);
        identity.SetResources(OAuthServices.Resource(site));
        identity.SetAuthorizationId(authorizationId);
        identity.SetDestinations(static _ => [Destinations.AccessToken]);
        return identity;
    }

    private static IResult Error(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }), [ServerScheme]);

    private sealed record VerifiedAccount(long Id, string? UserName, string? SecurityStamp, DateTimeOffset? LockoutEnd);
}

internal sealed record ProtectedResourceMetadata(string Resource, string[] AuthorizationServers, string[] ScopesSupported, string[] BearerMethodsSupported);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ProtectedResourceMetadata))]
[JsonSerializable(typeof(OAuthPruneCursor))]
internal sealed partial class OAuthJsonContext : JsonSerializerContext;
