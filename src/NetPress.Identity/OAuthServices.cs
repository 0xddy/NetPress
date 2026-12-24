using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.IdentityModel.Tokens;
using NetPress.Data;
using NetPress.Shells;
using NetPress.Sites;
using NetPress.Users;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>每个宿主独占的轻量临时占位密钥（256-bit 对称加密 + ECDSA P-256 签名），避免每次切换 Shell 重新生成。宿主退出时释放。</summary>
internal sealed class OAuthEphemeralKeys : IDisposable
{
    private readonly ECDsa _signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    internal SymmetricSecurityKey Encryption { get; }
    internal ECDsaSecurityKey Signing { get; }

    public OAuthEphemeralKeys()
    {
        Encryption = new(RandomNumberGenerator.GetBytes(32));
        Signing = new(_signing);
    }

    public void Dispose() => _signing.Dispose();
}

/// <summary>授权码、PKCE 与刷新令牌服务，实际颁发的凭据复用站点的数据保护密钥环。</summary>
internal static class OAuthServices
{
    public static void Add(IServiceCollection services, NetPressIdentityOptions settings, OAuthEphemeralKeys? keys)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(settings.OAuthAccessTokenLifetime, TimeSpan.Zero, nameof(settings.OAuthAccessTokenLifetime));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(settings.OAuthRefreshTokenLifetime, TimeSpan.Zero, nameof(settings.OAuthRefreshTokenLifetime));

        services.AddScoped<IOAuthApplicationService, OAuthApplicationService>();
        services.AddScoped<OAuthRefreshRedemptionTransaction>();
        services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore().UseDbContext<NetPressDbContext>().ReplaceDefaultEntities<long>();
                options.DisableEntityCaching();
            })
            .AddServer(options =>
            {
                options.SetAuthorizationEndpointUris("/connect/authorize")
                    .SetTokenEndpointUris("/connect/token")
                    .SetRevocationEndpointUris("/connect/revoke");
                options.AllowAuthorizationCodeFlow()
                    .AllowRefreshTokenFlow()
                    .RequireProofKeyForCodeExchange();
                // 全站使用同一资源标识，客户端的授权边界由登记的能力范围决定。
                options.IgnoreResourcePermissions();
                options.Configure(server =>
                {
                    server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain);
                    server.ClientAuthenticationMethods.Clear();
                    server.ClientAuthenticationMethods.Add(ClientAuthenticationMethods.None);
                });
                options.SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(5));
                options.SetAccessTokenLifetime(settings.OAuthAccessTokenLifetime);
                options.SetRefreshTokenLifetime(settings.OAuthRefreshTokenLifetime);
                // 严格轮换：不启用重用宽限期，并由原子兑换处理器保证同一旧刷新令牌不会在并发下签发多个后继凭据。
                options.SetRefreshTokenReuseLeeway(TimeSpan.Zero);
                // 替换默认回调匹配处理器，确保 RFC 8252 动态端口仅对规范 IP 回环端口生效，其余部分严格原文匹配。
                options.RemoveEventHandler(OpenIddictServerHandlers.Authentication.ValidateClientRedirectUri.Descriptor);
                options.AddEventHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(handler => handler
                    .UseScopedHandler<StrictValidateClientRedirectUri>()
                    .SetOrder(OpenIddictServerHandlers.Authentication.ValidateClientRedirectUri.Descriptor.Order));
                // 在签发新凭据前对旧刷新令牌执行单语句原子兑换并包裹新凭据落库事务，消除并发双签与撤销竞态窗口。
                options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
                    .UseScopedHandler<AtomicRefreshTokenRedemptionHandler>()
                    .SetOrder(OpenIddictServerHandlers.RedeemTokenEntry.Descriptor.Order - 100));
                // 按 RFC 8707 §2.2 在换证/刷新时仅收窄本次访问令牌受众，保留轮换刷新令牌的原授权完整资源集合。
                options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
                    .UseSingletonHandler<NarrowAccessTokenResourcesHandler>()
                    .SetOrder(OpenIddictServerHandlers.PrepareAccessTokenPrincipal.Descriptor.Order + 1));
                options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
                    .UseScopedHandler<CommitRefreshTokenRedemptionHandler>()
                    .SetOrder(OpenIddictServerHandlers.GenerateRefreshToken.Descriptor.Order + 100));
                // OAuth 令牌全部由持久的数据保护密钥保护；轻量对称加密与 ECDSA P-256 临时凭据满足协议栈启动校验。
                // 本阶段只提供 OAuth 2.0 授权码与刷新令牌，不签发需要持久非对称密钥的 OIDC 身份令牌。
                if (keys is null)
                    options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
                else
                    options.AddEncryptionKey(keys.Encryption).AddSigningKey(keys.Signing);
                options.UseDataProtection();
                var transport = options.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough();
                if (settings.AllowInsecureOAuth)
                {
                    transport.DisableTransportSecurityRequirement();
                }
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.UseDataProtection();
                options.UseAspNetCore();
                options.EnableTokenEntryValidation();
                options.EnableAuthorizationEntryValidation();
                options.AddEventHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>(handler => handler
                    .UseScopedHandler<OAuthIdentityValidator>()
                    .SetOrder(OpenIddictValidationHandlers.ValidateAccessToken.Descriptor.Order + 500));
                options.AddEventHandler<OpenIddictValidationEvents.ProcessChallengeContext>(handler => handler
                    .UseScopedHandler<OAuthChallenge>()
                    .SetOrder(OpenIddictValidationHandlers.AttachCustomChallengeParameters.Descriptor.Order - 500));
            });
        services.AddOptions<OpenIddictEntityFrameworkCoreOptions>().Configure<IServiceProvider>(static (options, sp) =>
        {
            // MySQL 8.x 禁止在 DELETE/UPDATE 子查询中再次引用目标表（Error 1093）；
            // OpenIddict 7.7.2 的 ExecuteDeleteAsync 批量清理与批量撤销会生成此类 SQL，
            // 故仅对 MySQL 启用官方 DisableBulkOperations 回退至分批实体操作，SQLite / PostgreSQL 保持批量执行。
            if (string.Equals(sp.GetService<NetPress.Data.IDatabaseProvider>()?.Name, "mysql", StringComparison.OrdinalIgnoreCase))
            {
                options.DisableBulkOperations = true;
            }
        });
        services.AddOptions<OpenIddictServerOptions>().Configure<ICapabilityRegistry, ISiteInfo, TimeProvider, ShellDescriptor>((options, capabilities, site, time, descriptor) =>
        {
            options.Issuer = new Uri(site.Current.Url);
            options.Resources.Add(new Uri(Resource(site)));
            if (IsMcpEnabled(descriptor))
            {
                options.Resources.Add(new Uri(McpResource(site)));
            }

            options.Scopes.Clear();
            options.Scopes.UnionWith(capabilities.All.Select(static capability => capability.Name));
            options.Scopes.Add(Scopes.OfflineAccess);
            options.TimeProvider = time;
        });
        services.AddOptions<OpenIddictValidationOptions>().Configure<ISiteInfo, TimeProvider, ShellDescriptor>((options, site, time, descriptor) =>
        {
            options.Audiences.Add(Resource(site));
            if (IsMcpEnabled(descriptor))
            {
                options.Audiences.Add(McpResource(site));
            }

            options.TimeProvider = time;
        });
    }

    internal const string McpModuleId = "netpress.mcp";
    internal const string McpEndpointPath = "/api/netpress.mcp/v1/mcp";
    internal const string McpProtectedResourceMetadataPath = "/.well-known/oauth-protected-resource/api/netpress.mcp/v1/mcp";

    public static bool IsMcpEnabled(ShellDescriptor? descriptor) =>
        descriptor?.Plugins.Any(static p => string.Equals(p.Id, McpModuleId, StringComparison.Ordinal)) == true;

    /// <summary>主站点根资源标识（遵循 OAuth 主域名契约，不信任未经校验的请求 Host）。</summary>
    public static string Resource(ISiteInfo site) => site.Current.Url.TrimEnd('/') + "/";

    /// <summary>MCP 端点资源标识（固定使用站点主域名作为规范 OAuth 入口，防止多域名 Host 注入）。</summary>
    public static string McpResource(ISiteInfo site) => site.Current.Url.TrimEnd('/') + McpEndpointPath;

    /// <summary>计算当前 HTTP 请求对应的目标受众：启用 MCP 且访问 <c>/api/netpress.mcp</c> 路径时为 MCP 资源 URI，其余为站点根资源。</summary>
    public static string ExpectedAudience(ISiteInfo site, HttpRequest? request, ShellDescriptor? descriptor) =>
        IsMcpEnabled(descriptor)
        && request is not null
        && request.Path.StartsWithSegments("/api/netpress.mcp", StringComparison.OrdinalIgnoreCase)
            ? McpResource(site)
            : Resource(site);

    public static string ProtectedResourceMetadataUrl(ISiteInfo site, HttpRequest? request, ShellDescriptor? descriptor) =>
        IsMcpEnabled(descriptor)
        && request is not null
        && request.Path.StartsWithSegments("/api/netpress.mcp", StringComparison.OrdinalIgnoreCase)
            ? site.Current.Url.TrimEnd('/') + McpProtectedResourceMetadataPath
            : Resource(site) + ".well-known/oauth-protected-resource";

    public static void ApplyChallenge(HttpContext http)
    {
        var site = http.RequestServices.GetRequiredService<ISiteInfo>();
        var descriptor = http.RequestServices.GetService<ShellDescriptor>();
        http.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{ProtectedResourceMetadataUrl(site, http.Request, descriptor)}\"";
    }
}

/// <summary>严格校验授权请求的 <c>redirect_uri</c>：仅对原生应用规范 IP 回环回调开放动态端口例外，其余组件精确比较。</summary>
internal sealed class StrictValidateClientRedirectUri(IOpenIddictApplicationManager applications)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateAuthorizationRequestContext context)
    {
        if (string.IsNullOrEmpty(context.ClientId) || string.IsNullOrEmpty(context.RedirectUri))
        {
            return;
        }

        var application = await applications.FindByClientIdAsync(context.ClientId, context.CancellationToken);
        if (application is null)
        {
            return;
        }

        var applicationType = await applications.GetApplicationTypeAsync(application, context.CancellationToken);
        var allowDynamicLoopback = string.Equals(applicationType, ApplicationTypes.Native, StringComparison.Ordinal);
        var registeredUris = await applications.GetRedirectUrisAsync(application, context.CancellationToken);
        foreach (var registered in registeredUris)
        {
            if (OAuthScopes.MatchesRedirectUri(registered, context.RedirectUri, allowDynamicLoopback))
            {
                return;
            }
        }

        context.Reject(
            error: Errors.InvalidRequest,
            description: "The specified 'redirect_uri' is not valid for this client application.");
    }
}

/// <summary>跟踪单次刷新令牌原子兑换期间开启的数据库事务；若签发流程提前拒绝或异常则随请求作用域自动回滚。</summary>
internal sealed class OAuthRefreshRedemptionTransaction : IAsyncDisposable
{
    private IDbContextTransaction? _transaction;

    internal bool HasActiveTransaction => _transaction is not null;

    internal async Task BeginAsync(NetPressDbContext db, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            _transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        }
    }

    internal async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (_transaction is { } tx)
        {
            _transaction = null;
            await using (tx)
            {
                await tx.CommitAsync(cancellationToken);
            }
        }
    }

    internal async Task RollbackAsync(CancellationToken cancellationToken)
    {
        if (_transaction is { } tx)
        {
            _transaction = null;
            await using (tx)
            {
                await tx.RollbackAsync(cancellationToken);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is { } tx)
        {
            _transaction = null;
            await tx.DisposeAsync();
        }
    }
}

/// <summary>
/// 刷新令牌严格轮换原子兑换处理器：在 <c>RedeemTokenEntry</c> 前执行单语句条件更新抢占旧 RT 兑换权，
/// 确保同一旧 RT 并发刷新最多一次生效、并发重放立即撤销同授权下全部活跃令牌，且已撤销的 RT 绝不会被并发兑换抵消。
/// </summary>
internal sealed class AtomicRefreshTokenRedemptionHandler(
    NetPressDbContext db,
    NetPressIdentityOptions identitySettings,
    TimeProvider time,
    OAuthRefreshRedemptionTransaction redemptionTx,
    IStringLocalizer translator)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        if (!context.Request.IsRefreshTokenGrantType())
        {
            return;
        }

        var tokenId = context.Principal?.GetTokenId();
        if (!long.TryParse(tokenId, NumberStyles.None, CultureInfo.InvariantCulture, out var tokenKey) || tokenKey <= 0)
        {
            context.Reject(Errors.InvalidGrant, translator["OAuth.TheRefreshTokenIsNoLongerValid"].Value);
            return;
        }

        await redemptionTx.BeginAsync(db, context.CancellationToken);

        // 事务内首条 SQL 即执行单表条件 UPDATE：SQLite 立即升级写锁、PostgreSQL/MySQL 获取行锁并重检条件，保证三库严格互斥。
        var redeemedAt = time.GetUtcNow().UtcDateTime;
        var nextConcurrencyToken = Guid.NewGuid().ToString();
        var updated = await db.Set<OpenIddictEntityFrameworkCoreToken<long>>()
            .Where(t => t.Id == tokenKey
                && t.Status == Statuses.Valid
                && (t.ExpirationDate == null || t.ExpirationDate > redeemedAt))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(static t => t.Status, Statuses.Redeemed)
                .SetProperty(static t => t.RedemptionDate, redeemedAt)
                .SetProperty(static t => t.ConcurrencyToken, nextConcurrencyToken),
                context.CancellationToken);

        if (updated == 0)
        {
            await redemptionTx.RollbackAsync(context.CancellationToken);
            var current = await db.Set<OpenIddictEntityFrameworkCoreToken<long>>().AsNoTracking()
                .Where(t => t.Id == tokenKey)
                .Select(t => new { t.Status, AuthorizationId = EF.Property<long?>(t, "AuthorizationId") })
                .SingleOrDefaultAsync(context.CancellationToken);
            // 并发重放（旧 RT 已被另一请求成功兑换）：按 RFC 9700 §4.14.2 立即撤销该授权下所有活跃令牌，保留 Redeemed 记录供后续重放继续检出。
            if (current is { Status: Statuses.Redeemed, AuthorizationId: { } authKey })
            {
                var revokeConcurrencyToken = Guid.NewGuid().ToString();
                await db.Set<OpenIddictEntityFrameworkCoreToken<long>>()
                    .Where(t => EF.Property<long?>(t, "AuthorizationId") == authKey && t.Status == Statuses.Valid)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(static t => t.Status, Statuses.Revoked)
                        .SetProperty(static t => t.ConcurrencyToken, revokeConcurrencyToken),
                        context.CancellationToken);
            }

            context.Reject(Errors.InvalidGrant, translator["OAuth.TheRefreshTokenIsNoLongerValid"].Value);
            return;
        }

        // 分离此前验证阶段跟踪的旧令牌实体，避免后续 RedeemTokenEntry 使用过期的 ConcurrencyToken 产生冲突。
        foreach (var entry in db.ChangeTracker.Entries<OpenIddictEntityFrameworkCoreToken<long>>().Where(e => e.Entity.Id == tokenKey).ToList())
        {
            entry.State = EntityState.Detached;
        }

        // 在取得旧 RT 独占权后复核授权与账户状态，确保已提交的授权撤销或账号状态变化绝不会被本次签发绕过。
        var authorizationId = context.Principal?.GetAuthorizationId();
        if (long.TryParse(authorizationId, NumberStyles.None, CultureInfo.InvariantCulture, out var authIdKey))
        {
            var authorization = await db.Set<OpenIddictEntityFrameworkCoreAuthorization<long>>().AsNoTracking()
                .Where(a => a.Id == authIdKey)
                .Select(static a => new { a.Status, a.CreationDate })
                .SingleOrDefaultAsync(context.CancellationToken);
            if (authorization is null || !string.Equals(authorization.Status, Statuses.Valid, StringComparison.Ordinal))
            {
                await redemptionTx.RollbackAsync(context.CancellationToken);
                context.Reject(Errors.InvalidGrant, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
                return;
            }

            if (identitySettings.OAuthRefreshAbsoluteLifetime is { } maxLifetime
                && maxLifetime > TimeSpan.Zero
                && (authorization.CreationDate is not { } created || time.GetUtcNow().UtcDateTime - created >= maxLifetime))
            {
                await redemptionTx.RollbackAsync(context.CancellationToken);
                context.Reject(Errors.InvalidGrant, translator["OAuth.AuthorizationHasReachedMaximumLifetimePleaseAuthorizeAgain"].Value);
                return;
            }
        }

        if (context.Principal is null || await OAuthIdentity.LoadAsync(context.Principal, db, time, context.CancellationToken) is null)
        {
            await redemptionTx.RollbackAsync(context.CancellationToken);
            context.Reject(Errors.InvalidGrant, translator["OAuth.TheAccountStatusHasChangedPleaseAuthorizeAgain"].Value);
        }
    }
}

/// <summary>按 RFC 8707 §2.2 在授权码兑换或刷新令牌请求携带 <c>resource</c> 时仅收窄访问令牌的受众与资源，保持刷新令牌的原授权资源不变。</summary>
internal sealed class NarrowAccessTokenResourcesHandler
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        if (context.AccessTokenPrincipal is { } accessTokenPrincipal
            && (context.Request.IsAuthorizationCodeGrantType() || context.Request.IsRefreshTokenGrantType()))
        {
            var requestedResources = context.Request.GetResources();
            if (!requestedResources.IsDefaultOrEmpty)
            {
                var narrowed = requestedResources.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                accessTokenPrincipal.SetResources(narrowed);
                accessTokenPrincipal.SetAudiences(narrowed);
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>在新访问令牌与轮换刷新令牌落库后、写入 HTTP 200 响应前提交原子兑换事务。</summary>
internal sealed class CommitRefreshTokenRedemptionHandler(OAuthRefreshRedemptionTransaction redemptionTx)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        if (redemptionTx.HasActiveTransaction)
        {
            await redemptionTx.CommitAsync(context.CancellationToken);
        }
    }
}

/// <summary>OAuth 认证失败时提供与当前请求路径匹配的资源元数据发现地址。</summary>
internal sealed class OAuthChallenge(ISiteInfo site, IHttpContextAccessor httpContextAccessor, ShellDescriptor? descriptor = null)
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessChallengeContext>
{
    public ValueTask HandleAsync(OpenIddictValidationEvents.ProcessChallengeContext context)
    {
        context.Parameters["resource_metadata"] = OAuthServices.ProtectedResourceMetadataUrl(site, httpContextAccessor.HttpContext?.Request, descriptor);
        return ValueTask.CompletedTask;
    }
}
