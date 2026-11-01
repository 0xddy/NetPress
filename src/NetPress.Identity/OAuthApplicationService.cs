using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Localization;
using NetPress.Users;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>通过 OpenIddict 管理客户端和授权，复用当前用户的能力判定。</summary>
internal sealed class OAuthApplicationService(
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    ICurrentUser user,
    ICapabilityChecker checker,
    ICapabilityRegistry capabilities,
    IStringLocalizer translator) : IOAuthApplicationService
{
    public async Task<IReadOnlyList<OAuthApplication>> ListAsync(CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        var result = new List<OAuthApplication>();
        await foreach (var application in applications.ListAsync(cancellationToken: cancellationToken))
        {
            result.Add(await MapAsync(application, cancellationToken));
        }

        return result;
    }

    public async Task<OAuthApplication> CreateAsync(OAuthApplicationDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await RequireAdminAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Trim().Length > 200)
        {
            throw new UserException(translator["OAuthApplication.EnterAnApplicationNameOfNoMoreThanCharacters"].Value);
        }

        if (draft.RedirectUris is null || draft.RedirectUris.Count == 0)
        {
            throw new UserException(translator["OAuthApplication.EnterARedirectURI"].Value);
        }

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = RandomNumberGenerator.GetHexString(32, lowercase: true),
            ClientType = ClientTypes.Public,
            ConsentType = ConsentTypes.Systematic,
            DisplayName = draft.Name.Trim(),
        };
        foreach (var address in draft.RedirectUris)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
                || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            {
                throw new UserException(translator["OAuthApplication.RedirectURIsMustUseHTTPSLoopbackAddressesMayUseHTTP"].Value);
            }

            descriptor.RedirectUris.Add(uri);
        }

        foreach (var scope in draft.Scopes)
        {
            if (!capabilities.Contains(scope))
            {
                throw new UserException(translator["OAuthApplication.CapabilityDoesNotExist", scope].Value);
            }

            descriptor.Permissions.Add(Permissions.Prefixes.Scope + scope);
        }

        descriptor.Permissions.UnionWith([
            Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.AuthorizationCode, Permissions.ResponseTypes.Code,
        ]);
        var created = await applications.CreateAsync(descriptor, cancellationToken);
        return await MapAsync(created, cancellationToken);
    }

    public async Task<bool> DeleteAsync(string clientId, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        var application = await applications.FindByClientIdAsync(clientId, cancellationToken);
        if (application is null)
        {
            return false;
        }

        await applications.DeleteAsync(application, cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<OAuthGrant>> ListGrantsAsync(CancellationToken cancellationToken = default)
    {
        var subject = RequireUser();
        var result = new List<OAuthGrant>();
        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken))
        {
            if (!await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken))
            {
                continue;
            }

            var applicationId = await authorizations.GetApplicationIdAsync(authorization, cancellationToken);
            var application = applicationId is null ? null : await applications.FindByIdAsync(applicationId, cancellationToken);
            if (application is null)
            {
                continue;
            }

            result.Add(new OAuthGrant(
                (await authorizations.GetIdAsync(authorization, cancellationToken))!,
                (await applications.GetClientIdAsync(application, cancellationToken))!,
                (await applications.GetDisplayNameAsync(application, cancellationToken))!,
                await authorizations.GetCreationDateAsync(authorization, cancellationToken),
                await authorizations.GetScopesAsync(authorization, cancellationToken)));
        }

        return result;
    }

    public async Task<bool> RevokeGrantAsync(string id, CancellationToken cancellationToken = default)
    {
        var subject = RequireUser();
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var key) || key <= 0)
        {
            return false;
        }

        var authorization = await authorizations.FindByIdAsync(id, cancellationToken);
        return authorization is not null
            && await authorizations.GetSubjectAsync(authorization, cancellationToken) == subject
            && await authorizations.TryRevokeAsync(authorization, cancellationToken);
    }

    private async Task RequireAdminAsync(CancellationToken cancellationToken)
    {
        RequireDirectIdentity();
        if (!await checker.HasAsync(user.Principal, Users.Capabilities.SiteSettings, cancellationToken))
        {
            throw new UnauthorizedAccessException(translator["OAuthApplication.YouDoNotHavePermissionToManageApplications"].Value);
        }
    }

    private string RequireUser()
    {
        RequireDirectIdentity();
        return user.Id?.ToString(CultureInfo.InvariantCulture) ?? throw new UnauthorizedAccessException(translator["Ability.PleaseLogIn"].Value);
    }

    private void RequireDirectIdentity()
    {
        if (!user.IsAuthenticated || user.Principal.HasClaim(static claim => claim.Type is NetPressClaims.TokenId or NetPressClaims.OAuthClientId))
        {
            throw new UnauthorizedAccessException(translator["OAuthApplication.UseASignedInSessionToManageApplicationGrants"].Value);
        }
    }

    private async Task<OAuthApplication> MapAsync(object application, CancellationToken cancellationToken) => new(
        (await applications.GetClientIdAsync(application, cancellationToken))!,
        (await applications.GetDisplayNameAsync(application, cancellationToken))!,
        await applications.GetRedirectUrisAsync(application, cancellationToken),
        [.. (await applications.GetPermissionsAsync(application, cancellationToken))
            .Where(static permission => permission.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal))
            .Select(static permission => permission[Permissions.Prefixes.Scope.Length..]).Order(StringComparer.Ordinal)]);
}
