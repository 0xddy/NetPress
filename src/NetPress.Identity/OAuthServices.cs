using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using NetPress.Data;
using NetPress.Sites;
using NetPress.Users;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>每个 Web 宿主独占的临时密钥，避免每次切换 Shell 后由首个请求重新生成。宿主退出时释放。</summary>
internal sealed class OAuthEphemeralKeys : IDisposable
{
    private readonly RSA _encryption = RSA.Create(4096);
    private readonly RSA _signing = RSA.Create(4096);

    internal RsaSecurityKey Encryption { get; }
    internal RsaSecurityKey Signing { get; }

    public OAuthEphemeralKeys()
    {
        Encryption = new(_encryption);
        Signing = new(_signing);
    }

    public void Dispose()
    {
        _encryption.Dispose();
        _signing.Dispose();
    }
}

/// <summary>授权码与 PKCE 服务，令牌使用站点已有的数据保护密钥环。</summary>
internal static class OAuthServices
{
    public static void Add(IServiceCollection services, NetPressIdentityOptions settings, OAuthEphemeralKeys? keys)
    {
        services.AddScoped<IOAuthApplicationService, OAuthApplicationService>();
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
                options.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
                // 全站使用同一资源标识，客户端的授权边界由登记的能力范围决定。
                options.IgnoreResourcePermissions();
                options.Configure(server =>
                {
                    server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain);
                    server.ClientAuthenticationMethods.Clear();
                    server.ClientAuthenticationMethods.Add(ClientAuthenticationMethods.None);
                });
                options.SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(5));
                options.SetAccessTokenLifetime(TimeSpan.FromMinutes(15));
                // OAuth 令牌全部由持久的数据保护密钥保护；这些临时凭据满足协议栈的配置要求。
                // 本阶段只提供 OAuth 2 授权码，不签发需要持久非对称密钥的 OIDC 身份令牌。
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
        services.AddOptions<OpenIddictServerOptions>().Configure<ICapabilityRegistry, ISiteInfo, TimeProvider>((options, capabilities, site, time) =>
        {
            options.Issuer = new Uri(site.Current.Url);
            options.Resources.Add(new Uri(Resource(site)));
            options.Scopes.Clear();
            options.Scopes.UnionWith(capabilities.All.Select(static capability => capability.Name));
            options.TimeProvider = time;
        });
        services.AddOptions<OpenIddictValidationOptions>().Configure<ISiteInfo, TimeProvider>((options, site, time) =>
        {
            options.Audiences.Add(Resource(site));
            options.TimeProvider = time;
        });
    }

    public static string Resource(ISiteInfo site) => site.Current.Url.TrimEnd('/') + "/";

    public static void ApplyChallenge(HttpContext http)
    {
        var site = http.RequestServices.GetRequiredService<ISiteInfo>();
        http.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{Resource(site)}.well-known/oauth-protected-resource\"";
    }
}

/// <summary>OAuth 认证失败时提供资源元数据的发现地址。</summary>
internal sealed class OAuthChallenge(ISiteInfo site) : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessChallengeContext>
{
    public ValueTask HandleAsync(OpenIddictValidationEvents.ProcessChallengeContext context)
    {
        context.Parameters["resource_metadata"] = OAuthServices.Resource(site) + ".well-known/oauth-protected-resource";
        return ValueTask.CompletedTask;
    }
}
