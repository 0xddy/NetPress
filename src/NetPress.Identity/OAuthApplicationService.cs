using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Data;
using NetPress.Users;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>通过 OpenIddict 管理客户端和授权，复用当前用户的能力判定。</summary>
internal sealed class OAuthApplicationService(
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    NetPressDbContext db,
    IServiceScopeFactory scopeFactory,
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

        var validatedUris = new List<Uri>(draft.RedirectUris.Count);
        var hasWebRedirect = false;
        var hasNativeRedirect = false;
        var allVerifiableHttps = true;
        foreach (var address in draft.RedirectUris)
        {
            if (!OAuthScopes.TryValidateRedirectUri(address, out var uri, out var isNative, out var isVerifiableHttps))
            {
                throw new UserException(translator["OAuthApplication.RedirectURIsMustUseHTTPSLoopbackAddressesMayUseHTTP"].Value);
            }

            validatedUris.Add(uri);
            if (isNative)
            {
                hasNativeRedirect = true;
            }
            else
            {
                hasWebRedirect = true;
            }

            allVerifiableHttps &= isVerifiableHttps;
        }

        if (hasWebRedirect && hasNativeRedirect)
        {
            throw new UserException(translator["OAuthApplication.CannotMixWebAndNativeRedirectURIs"].Value);
        }

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = RandomNumberGenerator.GetHexString(32, lowercase: true),
            ClientType = ClientTypes.Public,
            ApplicationType = hasNativeRedirect ? ApplicationTypes.Native : ApplicationTypes.Web,
            // 仅全部回调为可验证域名归属的 HTTPS Web 应用默认启用 Explicit（支持同意复用与 prompt=none）；
            // 原生私有 Scheme、回环回调与非域名归属 HTTPS 回调遵循 RFC 8252 §8.6 与 OAuth 2.1 草案保持 Systematic 显式交互。
            ConsentType = allVerifiableHttps ? ConsentTypes.Explicit : ConsentTypes.Systematic,
            DisplayName = draft.Name.Trim(),
        };
        foreach (var uri in validatedUris)
        {
            descriptor.RedirectUris.Add(uri);
        }

        var allowOfflineAccess = false;
        foreach (var rawScope in draft.Scopes ?? [])
        {
            var scope = rawScope?.Trim();
            if (string.IsNullOrEmpty(scope))
            {
                throw new UserException(translator["OAuthApplication.CapabilityDoesNotExist", rawScope ?? ""].Value);
            }

            if (OAuthScopes.IsProtocolScope(scope))
            {
                allowOfflineAccess = true;
                continue;
            }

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
        if (allowOfflineAccess)
        {
            descriptor.Permissions.Add(Permissions.GrantTypes.RefreshToken);
        }

        object created;
        try
        {
            created = await applications.CreateAsync(descriptor, cancellationToken);
        }
        catch (OpenIddictExceptions.ValidationException)
        {
            throw new UserException(translator["OAuthApplication.RedirectURIsMustUseHTTPSLoopbackAddressesMayUseHTTP"].Value);
        }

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

        // 若调用方已开启外部事务，不在其事务内静默回滚或循环重试，单次执行并在并发冲突时明确抛出冲突异常。
        if (db.Database.CurrentTransaction is not null)
        {
            try
            {
                return (await RevokeGrantCoreAsync(id, subject, authorizations, tokens, db, manageTransaction: false, cancellationToken))!.Value;
            }
            catch (Exception ex) when (IsRetryableConcurrencyException(ex))
            {
                throw new UserConflictException(translator["OAuthApplication.GrantRevocationConflictPleaseRetry"].Value);
            }
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            // 每次重试使用独立作用域与全新 DbContext，确保 MySQL 非批量路径回滚后不残留已修改的 Authorization/Token 跟踪状态。
            await using var attemptScope = scopeFactory.CreateAsyncScope();
            var scopedAuthorizations = attemptScope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var scopedTokens = attemptScope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var scopedDb = attemptScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            try
            {
                var outcome = await RevokeGrantCoreAsync(id, subject, scopedAuthorizations, scopedTokens, scopedDb, manageTransaction: true, cancellationToken);
                if (outcome is not null)
                {
                    return outcome.Value;
                }
            }
            catch (Exception ex) when (IsRetryableConcurrencyException(ex))
            {
            }
        }

        await using (var finalScope = scopeFactory.CreateAsyncScope())
        {
            var scopedAuthorizations = finalScope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            var scopedTokens = finalScope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var latest = await scopedAuthorizations.FindByIdAsync(id, cancellationToken);
            if (latest is not null
                && string.Equals(await scopedAuthorizations.GetSubjectAsync(latest, cancellationToken), subject, StringComparison.Ordinal)
                && await scopedAuthorizations.HasStatusAsync(latest, Statuses.Revoked, cancellationToken))
            {
                await RevokeTokensForAlreadyRevokedGrantAsync(id, scopedTokens, cancellationToken);
                return false;
            }
        }

        throw new UserConflictException(translator["OAuthApplication.GrantRevocationConflictPleaseRetry"].Value);
    }

    private async Task<bool?> RevokeGrantCoreAsync(
        string id,
        string subject,
        IOpenIddictAuthorizationManager authorizationManager,
        IOpenIddictTokenManager tokenManager,
        NetPressDbContext context,
        bool manageTransaction,
        CancellationToken cancellationToken)
    {
        var authorization = await authorizationManager.FindByIdAsync(id, cancellationToken);
        if (authorization is null
            || !string.Equals(await authorizationManager.GetSubjectAsync(authorization, cancellationToken), subject, StringComparison.Ordinal))
        {
            return false;
        }

        if (await authorizationManager.HasStatusAsync(authorization, Statuses.Revoked, cancellationToken))
        {
            await RevokeTokensForAlreadyRevokedGrantAsync(id, tokenManager, cancellationToken);
            return false;
        }

        await using var tx = manageTransaction
            ? await context.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            if (!await authorizationManager.TryRevokeAsync(authorization, cancellationToken))
            {
                if (tx is not null)
                {
                    await tx.RollbackAsync(cancellationToken);
                    return null;
                }

                throw new UserConflictException(translator["OAuthApplication.GrantRevocationConflictPleaseRetry"].Value);
            }

            await tokenManager.RevokeByAuthorizationIdAsync(id, cancellationToken);
            if (tx is not null)
            {
                await tx.CommitAsync(cancellationToken);
            }

            return true;
        }
        catch (Exception ex) when (IsRetryableConcurrencyException(ex))
        {
            if (tx is not null)
            {
                await tx.RollbackAsync(cancellationToken);
                return null;
            }

            throw;
        }
    }

    private async Task RevokeTokensForAlreadyRevokedGrantAsync(string id, IOpenIddictTokenManager tokenManager, CancellationToken cancellationToken)
    {
        try
        {
            await tokenManager.RevokeByAuthorizationIdAsync(id, cancellationToken);
        }
        catch (Exception ex) when (IsRetryableConcurrencyException(ex))
        {
            // 若在独立作用域内仍有并发冲突，补一次干净作用域的幂等清理。
            await using var retryScope = scopeFactory.CreateAsyncScope();
            var retryTokens = retryScope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            try
            {
                await retryTokens.RevokeByAuthorizationIdAsync(id, cancellationToken);
            }
            catch (Exception retryEx) when (IsRetryableConcurrencyException(retryEx))
            {
                throw new UserConflictException(translator["OAuthApplication.GrantRevocationConflictPleaseRetry"].Value);
            }
        }
    }

    /// <summary>
    /// 识别可重试的并发冲突异常：除单实体并发异常外，兼容 MySQL <c>DisableBulkOperations</c> 下
    /// OpenIddict <c>RevokeByAuthorizationIdAsync</c> 逐条更新抛出的 <see cref="AggregateException"/>。
    /// </summary>
    internal static bool IsRetryableConcurrencyException(Exception exception) => exception switch
    {
        OpenIddictExceptions.ConcurrencyException or DbUpdateConcurrencyException => true,
        AggregateException aggregate => FlattenAllRetryable(aggregate),
        _ => false,
    };

    private static bool FlattenAllRetryable(AggregateException aggregate)
    {
        var flattened = aggregate.Flatten().InnerExceptions;
        return flattened.Count > 0 && flattened.All(static inner =>
            inner is OpenIddictExceptions.ConcurrencyException or DbUpdateConcurrencyException);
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

    private async Task<OAuthApplication> MapAsync(object application, CancellationToken cancellationToken)
    {
        var permissions = await applications.GetPermissionsAsync(application, cancellationToken);
        var scopes = permissions
            .Where(static permission => permission.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal))
            .Select(static permission => permission[Permissions.Prefixes.Scope.Length..])
            .ToList();
        if (permissions.Contains(Permissions.GrantTypes.RefreshToken, StringComparer.Ordinal))
        {
            scopes.Add(Scopes.OfflineAccess);
        }

        scopes.Sort(StringComparer.Ordinal);
        return new(
            (await applications.GetClientIdAsync(application, cancellationToken))!,
            (await applications.GetDisplayNameAsync(application, cancellationToken))!,
            await applications.GetRedirectUrisAsync(application, cancellationToken),
            scopes);
    }
}
