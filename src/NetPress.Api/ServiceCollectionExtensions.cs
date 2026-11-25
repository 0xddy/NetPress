using System.Diagnostics;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NetPress.Abilities;
using NetPress.Api.Abilities;
using NetPress.Api.Endpoints;
using NetPress.Api.Models;
using NetPress.Api.OpenApi;
using NetPress.Data;
using NetPress.Kernel.Http;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Users;
using Scalar.AspNetCore;

namespace NetPress.Api;

/// <summary>注册 REST 基础设施与核心资源端点。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>评论模块的 ID：它启用时才映射评论端点与前台评论表单。</summary>
    public const string CommentsModuleId = "netpress.comments";

    /// <summary>
    /// 注册 API 注册表（每个 Shell 一份，插件 <c>shell.Api.Map</c>）、Shell 内的路由与授权、防伪、Problem Details、JSON 选项、OpenAPI 文档，
    /// 以及把核心资源端点、插件端点、账户页面、文档页装进 Shell 管线（在认证之后、前端控制器之前）。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configure">选项。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressApi(this IServiceCollection services, Action<ApiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new ApiOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddProblemDetails(static details => details.CustomizeProblemDetails = RequestErrors.Customize);
        services.AddSingleton<IShellRegistryContributor, ApiRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, context) =>
        {
            var settings = host.GetRequiredService<ApiOptions>();
            var configuration = context.HostServices.GetService<IConfiguration>();
            shell.AddSingleton(settings);
            // 没接翻译子系统的宿主：端点与 Problem Details 用源语言翻译器兜底（接了的话 AddNetPressLocalization 已经登记）
            shell.TryAddSingleton(I18n.Source);
            shell.TryAddSingleton(I18n.SourceFactory);
            shell.AddSingleton(host.GetRequiredService<ShellHost>());
            shell.AddSingleton(host.GetRequiredService<IShellDescriptorStore>());
            shell.AddSingleton(host.GetRequiredService<IPluginCatalog>());
            shell.AddSingleton(host.GetRequiredService<IPluginInstaller>());
            // 诊断页与插件更新端点要的宿主单例：更新器、熔断器、激活状态、插件选项
            shell.AddSingleton(host.GetRequiredService<IPluginUpdater>());
            shell.AddSingleton(host.GetRequiredService<PluginCircuitBreaker>());
            shell.AddSingleton(host.GetRequiredService<IPluginStateStore>());
            shell.AddSingleton(host.GetRequiredService<IOptions<PluginOptions>>());
            shell.AddSingleton(host.GetRequiredService<SiteStore>());
            // 端点路由中间件要诊断监听器：宿主有就用宿主的，命令行与测试里自建
            var listener = host.GetService<DiagnosticListener>() ?? new DiagnosticListener("NetPress.Shell");
            shell.AddSingleton(listener);
            shell.AddSingleton<DiagnosticSource>(listener);
            shell.AddRouting();
            shell.AddAuthorization();
            shell.AddAntiforgery(antiforgery =>
            {
                antiforgery.HeaderName = settings.CsrfHeaderName;
                antiforgery.Cookie.Name = settings.CsrfCookieName;
                antiforgery.Cookie.SameSite = SameSiteMode.Lax;
            });
            shell.AddProblemDetails(static details => details.CustomizeProblemDetails = RequestErrors.Customize);
            var windowSeconds = Math.Clamp(configuration?.GetValue<int?>("Api:RateLimits:WindowSeconds") ?? 60, 1, 3600);
            var writeLimit = Math.Clamp(configuration?.GetValue<int?>("Api:RateLimits:WritePermitLimit") ?? 60, 1, 100000);
            var searchLimit = Math.Clamp(configuration?.GetValue<int?>("Api:RateLimits:SearchPermitLimit") ?? 120, 1, 100000);
            var publicLimit = Math.Clamp(configuration?.GetValue<int?>("Api:RateLimits:PublicPermitLimit") ?? 300, 1, 100000);
            var window = TimeSpan.FromSeconds(windowSeconds);
            shell.AddRateLimiter(limiter =>
            {
                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.OnRejected = static async (rejected, ct) =>
                {
                    if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    {
                        rejected.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                    }

                    await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(rejected.HttpContext);
                };
                limiter.AddPolicy(ApiRateLimitPolicies.Write, http => FixedWindow(http, ApiRateLimitPolicies.Write, writeLimit, window));
                limiter.AddPolicy(ApiRateLimitPolicies.Search, http => FixedWindow(http, ApiRateLimitPolicies.Search, searchLimit, window));
                limiter.AddPolicy(ApiRateLimitPolicies.Public, http => FixedWindow(http, ApiRateLimitPolicies.Public, publicLimit, window));
            });
            // 找回密码与注册的限速（每个 Shell 一份，只在内存里）
            shell.AddSingleton<AccountThrottle>();
            shell.AddSingleton<LinkPreviewReader>();
            shell.ConfigureHttpJsonOptions(static json => json.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default));
            shell.AddScoped<ContentJson>();
            shell.AddSingleton(static sp => (AbilityRegistry)sp.GetRequiredService<IAbilityRegistry>());
            shell.AddScoped<IAbilityService, AbilityService>();
            if (settings.Docs)
            {
                shell.AddEndpointsApiExplorer();
                shell.AddOpenApi("v1", static openApi => openApi.AddDocumentTransformer<ContentSchemaTransformer>());
            }
        }));
        services.AddSingleton<IShellPipelineContributor, ErrorPipeline>();
        services.AddSingleton<IShellPipelineContributor, ApiPipeline>();
        return services;
    }

    private sealed class ErrorPipeline : IShellPipelineContributor
    {
        // 请求语言选定后进入，涵盖路由绑定、端点、页面和结果输出。
        public int Order => -899;

        public void Configure(IApplicationBuilder app, ShellBuildContext context) => app.UseNetPressErrors();
    }

    private static RateLimitPartition<string> FixedWindow(HttpContext http, string policy, int permitLimit, TimeSpan window)
    {
        var userPart = http.User.GetUserId() is { } id ? "u:" + id.ToString(CultureInfo.InvariantCulture) : "ip:" + (ClientAddresses.Normalize(http.Connection.RemoteIpAddress) ?? "-");
        return RateLimitPartition.GetFixedWindowLimiter(
            policy + "|" + userPart,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    }

    private sealed class ApiRegistryContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            registries.Add(typeof(IApiRegistry), new ApiRegistry(), RegistrySet.CorePluginId);
            var abilities = new AbilityRegistry();
            CoreAbilities.Register(abilities);
            registries.Add(typeof(IAbilityRegistry), abilities, RegistrySet.CorePluginId);
        }
    }

    /// <summary>路由 → 授权 → 防伪 → 端点；没匹配的请求继续往后走到前端控制器。其他子系统的端点（后台页面）经 <see cref="IShellEndpointContributor"/> 映射进同一张端点表。</summary>
    private sealed class ApiPipeline(IEnumerable<IShellEndpointContributor> endpointContributors) : IShellPipelineContributor
    {
        private static readonly ActivitySource Activities = new("NetPress.Api");
        private readonly IReadOnlyList<IShellEndpointContributor> _endpointContributors = [.. endpointContributors.OrderBy(static c => c.Order)];

        public int Order => 0;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            var options = app.ApplicationServices.GetRequiredService<ApiOptions>();
            var registry = app.ApplicationServices.GetRequiredService<IApiRegistry>();
            var commentsEnabled = context.Descriptor.Plugins.Any(static p => p.Id == CommentsModuleId);
            app.Use(static async (http, next) =>
            {
                try
                {
                    await next(http);
                }
                catch (Exception error) when (error is not OperationCanceledException && Activities.HasListeners())
                {
                    using var activity = Activities.StartActivity("request.error");
                    activity?.SetTag("error.type", error.GetType().FullName);
                    activity?.SetTag("code.function.name", error.TargetSite?.Name);
                    throw;
                }
            });
            app.UseRouting();
            app.UseAuthorization();
            app.UseRateLimiter();
            app.UseAntiforgery();
            app.Use(PublicRestResponseCache.InvokeAsync);
            app.UseEndpoints(endpoints =>
            {
                var api = endpoints.MapGroup("/api/v1").AddEndpointFilter<CookieCsrfFilter>();
                ContentEndpoints.Map(api);
                EditorNoteEndpoints.Map(api);
                TermEndpoints.Map(api);
                MediaEndpoints.Map(api);
                UserEndpoints.Map(api);
                OAuthApplicationEndpoints.Map(api);
                RoleEndpoints.Map(api);
                TypeEndpoints.Map(api);
                AbilityEndpoints.Map(api);
                MenuEndpoints.Map(api);
                SharedNavigationEndpoints.Map(api);
                SiteEndpoints.Map(api);
                LinkPreviewEndpoints.Map(api);
                PatternEndpoints.Map(api);
                IconEndpoints.Map(api);
                SetupEndpoints.Map(api);
                AdminEndpoints.Map(api);
                TransferEndpoints.Map(api);
                AuditEndpoints.Map(api);
                DiagnosticsEndpoints.Map(api);
                if (commentsEnabled)
                {
                    CommentEndpoints.Map(api);
                }

                AccountPages.Map(endpoints);
                foreach (var mapping in registry.All)
                {
                    var group = endpoints.MapGroup(mapping.Prefix).AddEndpointFilter<CookieCsrfFilter>();
                    mapping.Configure(group);
                    PublicRestResponseCache.AllowPluginOptIn(group);
                }

                if (options.Docs)
                {
                    endpoints.MapOpenApi("/api/openapi/{documentName}.json");
                    endpoints.MapScalarApiReference(options.DocsPath, scalar =>
                    {
                        scalar.OpenApiRoutePattern = "/api/openapi/{documentName}.json";
                        scalar.AddDocument("v1", "NetPress API v1");
                    });
                }

                foreach (var contributor in _endpointContributors)
                {
                    contributor.Map(endpoints, context);
                }
            });
        }
    }
}

/// <summary>cookie 登录的写请求必须带防伪头（令牌登录与匿名请求不查；浏览器表单端点自己校验）。</summary>
public sealed class CookieCsrfFilter : IEndpointFilter
{
    private readonly IAntiforgery _antiforgery;

    /// <summary>创建过滤器。</summary>
    /// <param name="antiforgery">防伪。</param>
    public CookieCsrfFilter(IAntiforgery antiforgery)
    {
        ArgumentNullException.ThrowIfNull(antiforgery);
        _antiforgery = antiforgery;
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var method = http.Request.Method;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method) && IsCookieAuthenticated(http))
        {
            try
            {
                await _antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException ex)
            {
                return Problems.Detail(StatusCodes.Status403Forbidden, "Comment.MissingOrInvalidAntiForgeryToken", ex.Message);
            }
        }

        return await next(context);
    }

    private static bool IsCookieAuthenticated(HttpContext http) =>
        http.User.Identities.Any(static i => i.IsAuthenticated && i.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme);
}
