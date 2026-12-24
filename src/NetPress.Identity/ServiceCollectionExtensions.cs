using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Routing;
using NetPress.Users;
using OpenIddict.Server;
using OpenIddict.Validation;

namespace NetPress.Identity;

/// <summary>注册身份子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册用户目录、角色目录、能力注册表与判定、内容资源授权、当前用户，以及 Identity 核心服务、cookie 认证与授权
    /// （每个 Shell 一份，账户与角色的表在核心 DbContext 里）；宿主侧注册数据保护与 <see cref="IHttpContextAccessor"/>。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configure">宿主级选项：密钥目录、应用名、cookie。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressIdentity(this IServiceCollection services, Action<NetPressIdentityOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new NetPressIdentityOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        var dataProtection = services.AddDataProtection().SetApplicationName(options.ApplicationName);
        if (options.KeysDirectory is { } directory)
        {
            Directory.CreateDirectory(directory);
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(directory));
        }
        else
        {
            dataProtection.UseEphemeralDataProtectionProvider();
        }

        services.AddHttpContextAccessor();
        services.AddSingleton<OAuthEphemeralKeys>();
        services.AddSingleton<IShellRegistryContributor, IdentityRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, IdentityJobRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, _) =>
        {
            var settings = host.GetRequiredService<NetPressIdentityOptions>();
            shell.AddSingleton(host.GetRequiredService<IDataProtectionProvider>());
            shell.AddSingleton(host.GetRequiredService<IHttpContextAccessor>());
            shell.AddSingleton(settings);
            shell.TryAddSingleton(I18n.Source);
            // 轻量对称加密与 ECDSA P-256 占位密钥按宿主单例跨 Shell 复用，避免重复生成。
            OAuthServices.Add(shell, settings, host.GetRequiredService<OAuthEphemeralKeys>());

            shell.AddIdentityCore<UserRecord>(identity =>
                {
                    identity.User.RequireUniqueEmail = true;
                    identity.User.AllowedUserNameCharacters = "";   // 允许中文等任意字符，只禁空白（见 UserDirectory）
                    identity.Password.RequiredLength = 8;
                    identity.Password.RequireDigit = false;
                    identity.Password.RequireLowercase = false;
                    identity.Password.RequireUppercase = false;
                    identity.Password.RequireNonAlphanumeric = false;
                    identity.Lockout.MaxFailedAccessAttempts = 10;
                    identity.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                })
                .AddRoles<RoleRecord>()
                .AddEntityFrameworkStores<NetPressDbContext>()
                .AddUserManager<NetPressUserManager>()
                .AddDefaultTokenProviders();   // 找回密码的令牌（数据保护签名，默认一天有效）
            shell.AddScoped<IUserStore<UserRecord>, AuthInvalidatingUserStore>();

            // 默认方案按请求选：带 Bearer 令牌走令牌方案，否则 cookie；API 路径下未登录给 401 / 403 而不是跳登录页
            shell.AddAuthentication(NetPressAuthentication.DefaultScheme)
                .AddPolicyScheme(NetPressAuthentication.DefaultScheme, "NetPress", static policy =>
                    policy.ForwardDefaultSelector = static http => !NetPressAuthentication.HasBearerToken(http.Request)
                        ? NetPressAuthentication.CookieScheme
                        : http.Request.Headers.Authorization.ToString()["Bearer ".Length..].TrimStart().StartsWith("np_", StringComparison.Ordinal)
                            ? NetPressAuthentication.TokenScheme
                            : NetPressAuthentication.OAuthScheme)
                .AddCookie(cookie =>
                {
                    cookie.Cookie.Name = settings.CookieName;
                    cookie.Cookie.HttpOnly = true;
                    cookie.Cookie.SameSite = SameSiteMode.Lax;
                    cookie.ExpireTimeSpan = settings.SessionLength;
                    cookie.SlidingExpiration = true;
                    cookie.LoginPath = "/account/login";
                    cookie.LogoutPath = "/account/logout";
                    cookie.AccessDeniedPath = "/account/denied";
                    cookie.Events.OnSigningIn = CookieSession.SigningInAsync;
                    cookie.Events.OnValidatePrincipal = CookieSession.ValidatePrincipalAsync;
                    cookie.Events.OnRedirectToLogin = static context =>
                    {
                        if (IsApi(context.Request))
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            OAuthServices.ApplyChallenge(context.HttpContext);
                        }
                        else if (IsAdmin(context.Request))
                        {
                            // 后台有自己的登录页；returnUrl 只带路径与查询串（不带主机，防开放跳转）
                            var returnUrl = context.Request.PathBase + context.Request.Path + context.Request.QueryString;
                            context.Response.Redirect($"/admin/login?returnUrl={Uri.EscapeDataString(returnUrl)}");
                        }
                        else
                        {
                            context.Response.Redirect(context.RedirectUri);
                        }

                        return Task.CompletedTask;
                    };
                    cookie.Events.OnRedirectToAccessDenied = static context =>
                    {
                        if (IsApi(context.Request))
                        {
                            context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        }
                        else
                        {
                            context.Response.Redirect(context.RedirectUri);
                        }

                        return Task.CompletedTask;
                    };
                })
                .AddScheme<AuthenticationSchemeOptions, AccessTokenAuthenticationHandler>(NetPressAuthentication.TokenScheme, null);
            shell.AddAuthorizationCore();
            shell.AddSingleton(sp =>
            {
                var configuredSeconds = settings.AuthCacheSeconds;
                if (configuredSeconds <= 0 && host.GetService<IConfiguration>() is { } configuration)
                {
                    configuredSeconds = configuration.GetValue("Identity:AuthCacheSeconds", 0);
                }

                var effectiveOptions = configuredSeconds == settings.AuthCacheSeconds
                    ? settings
                    : new NetPressIdentityOptions { AuthCacheSeconds = configuredSeconds };
                return new ShellAuthSnapshotCache(effectiveOptions, sp.GetRequiredService<TimeProvider>());
            });
            shell.AddScoped<RequestAuthContext>();
            shell.AddScoped<IAuthorizationHandler, ContentOperationHandler>();
            shell.AddScoped<IClaimsTransformation>(static sp => new RoleClaimsTransformation(sp.GetRequiredService<NetPressDbContext>())
            {
                AuthContext = sp.GetRequiredService<RequestAuthContext>(),
            });
            shell.AddScoped<IAccessTokenService, AccessTokenService>();

            shell.AddScoped<ICurrentUser>(static sp => new CurrentUser(
                sp.GetRequiredService<IHttpContextAccessor>(),
                sp.GetRequiredService<IUserDirectory>())
            {
                AuthContext = sp.GetRequiredService<RequestAuthContext>(),
            });
            shell.AddScoped<ICapabilityChecker>(static sp => new CapabilityChecker(
                sp.GetRequiredService<NetPressDbContext>(),
                sp.GetRequiredService<ICapabilityRegistry>(),
                sp.GetRequiredService<IHooks>())
            {
                AuthContext = sp.GetRequiredService<RequestAuthContext>(),
            });
            shell.AddScoped<IContentAuthorizer, ContentAuthorizer>();
            shell.AddScoped<IUserDirectory>(static sp => new UserDirectory(
                sp.GetRequiredService<NetPressDbContext>(),
                sp.GetRequiredService<UserManager<UserRecord>>(),
                sp.GetRequiredService<IRoleDirectory>(),
                sp.GetRequiredService<ISlugGenerator>(),
                sp.GetRequiredService<IHooks>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<UserDirectory>>(),
                sp.GetService<IPasswordHashVerifierRegistry>())
            {
                AuthContext = sp.GetRequiredService<RequestAuthContext>(),
            });
            shell.AddScoped<IRoleDirectory>(static sp =>
            {
                var directory = ActivatorUtilities.CreateInstance<RoleDirectory>(sp);
                directory.AuthContext = sp.GetRequiredService<RequestAuthContext>();
                return directory;
            });
            shell.AddScoped<IUserSignInService, UserSignInService>();
        }));
        services.AddSingleton<IShellPipelineContributor, AuthenticationPipeline>();
        services.AddSingleton<IShellEndpointContributor, OAuthEndpoints>();
        return services;
    }

    private static bool IsApi(HttpRequest request) => request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);

    private static bool IsAdmin(HttpRequest request) => request.Path.StartsWithSegments("/admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>身份核心注册表：能力注册表与外部历史密码校验注册表。</summary>
    private sealed class IdentityRegistryContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            registries.Add(typeof(ICapabilityRegistry), new CapabilityRegistry(registries.Get<IContentTypeRegistry>(), registries.Get<ITaxonomyRegistry>()), RegistrySet.CorePluginId);
            registries.Add(typeof(IPasswordHashVerifierRegistry), new PasswordHashVerifierRegistry(), RegistrySet.CorePluginId);
        }
    }

    /// <summary>后置登记身份维护任务：不要求 <c>AddNetPressJobs</c> 先于 <c>AddNetPressIdentity</c> 调用。</summary>
    private sealed class IdentityJobRegistryContributor : IShellRegistryContributor
    {
        public int Order => 100;

        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            if (registries.TryGet<IJobRegistry>(out var jobs))
            {
                jobs.AddRecurring<PruneOAuthJob>(PruneOAuthJob.JobType, PruneOAuthJob.Schedule);
            }
        }
    }

    /// <summary>认证中间件排在最前：之后的每个中间件都能看到 <c>HttpContext.User</c>。</summary>
    private sealed class AuthenticationPipeline : IShellPipelineContributor
    {
        public int Order => -1000;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            var server = app.ApplicationServices.GetRequiredService<IOptionsMonitorCache<OpenIddictServerOptions>>();
            var validation = app.ApplicationServices.GetRequiredService<IOptionsMonitorCache<OpenIddictValidationOptions>>();
            app.ApplicationServices.GetRequiredService<SiteSnapshotProvider>().Refreshed += () =>
            {
                server.Clear();
                validation.Clear();
            };
            app.UseAuthentication();
            if (app.ApplicationServices.GetRequiredService<HookTable>().HasHandlers(RequestHooks.Authenticated))
            {
                app.Use(static async (http, next) =>
                {
                    var hooks = http.RequestServices.GetRequiredService<IHooks>();
                    await hooks.DoAsync(RequestHooks.Authenticated, http, http.RequestAborted);
                    await next(http);
                });
            }
        }
    }
}
