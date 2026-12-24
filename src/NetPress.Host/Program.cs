using Microsoft.Extensions.Diagnostics.HealthChecks;
using NetPress.Admin;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.MySql;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Diagnostics;
using NetPress.Host;
using NetPress.Identity;
using NetPress.Jobs;
using NetPress.Kernel;
using NetPress.Kernel.Diagnostics;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Mail;
using NetPress.Media;
using NetPress.Modules.Audit;
using NetPress.Modules.ClassicEditor;
using NetPress.Modules.Comments;
using NetPress.Modules.Feeds;
using NetPress.Modules.Mcp;
using NetPress.Modules.Menus;
using NetPress.Modules.Notifications;
using NetPress.Modules.Posts;
using NetPress.Modules.Search;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Modules.Webhooks;
using NetPress.Routing;
using NetPress.Theming;
using NetPress.Transfer;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(static options => options.AddServerHeader = false);

// 数据目录：SQLite 库、上传文件、插件包缓存、密钥。容器里挂到 /data。
var dataDirectory = HostPaths.ResolveDataDirectory(builder.Configuration, builder.Environment);

// 组合根：唯一知道「具体用哪个数据库」的地方。
IDatabaseProvider database = builder.Configuration["Database:Provider"]?.ToUpperInvariant() switch
{
    "POSTGRESQL" or "POSTGRES" or "NPGSQL" => new PostgreSqlDatabaseProvider(),
    "MYSQL" => new MySqlDatabaseProvider(),
    null or "" or "SQLITE" => new SqliteDatabaseProvider(builder.Configuration),
    _ => throw new InvalidOperationException("Database:Provider 必须是 sqlite、postgresql 或 mysql。"),
};
var configuredConnectionString = builder.Configuration.GetConnectionString("netpress");
if (database is not SqliteDatabaseProvider && string.IsNullOrWhiteSpace(configuredConnectionString))
{
    throw new InvalidOperationException($"数据库提供者 {database.Name} 必须配置 ConnectionStrings:netpress。");
}

var connectionString = string.IsNullOrWhiteSpace(configuredConnectionString)
    ? $"Data Source={Path.Combine(dataDirectory, "netpress.db")}"
    : configuredConnectionString;

builder.Services
    // 数据层先注册：它的启动迁移要在 Shell 引导之前跑
    .AddNetPressData(database, connectionString, builder.Configuration)
    .AddNetPressKernel(builder.Configuration, kernel => kernel
        // 编译期引用的内置模块：清单嵌在程序集里，与第三方插件走同一套入口
        .AddBuiltInPlugins(
            typeof(PostsPlugin).Assembly,
            typeof(CommentsPlugin).Assembly,
            typeof(MenusPlugin).Assembly,
            typeof(SeoPlugin).Assembly,
            typeof(FeedsPlugin).Assembly,
            typeof(SitemapsPlugin).Assembly,
            typeof(SearchPlugin).Assembly,
            typeof(WebhooksPlugin).Assembly,
            typeof(McpPlugin).Assembly,
            typeof(AuditPlugin).Assembly,
            typeof(NotificationsPlugin).Assembly)
        .AddBuiltInPlugins(enabledByDefault: false, typeof(ClassicEditorPlugin).Assembly)
        // 开发环境里处理器的异常直接抛出，生产环境隔离并计熔断
        .ConfigureShell(shell => shell.Hooks.ExceptionPolicy = builder.Environment.IsDevelopment() ? HookExceptionPolicy.Throw : HookExceptionPolicy.Isolate)
        // 开发目录插件的影子副本放在数据目录下
        .ConfigurePlugins(plugins =>
        {
            // 配置里没写或写了空串都取数据目录下的默认位置（配置绑定先于这里跑，空串不是 null）
            if (string.IsNullOrWhiteSpace(plugins.ShadowCopyDirectory))
            {
                plugins.ShadowCopyDirectory = Path.Combine(dataDirectory, "shadow");
            }

            if (string.IsNullOrWhiteSpace(plugins.InstallDirectory))
            {
                plugins.InstallDirectory = Path.Combine(dataDirectory, "plugins");
            }
        }))
    .AddNetPressContent()
    .AddNetPressRouting()
    .AddNetPressTheming(builder.Configuration, dataDirectory)
    .AddNetPressBlocks()
    .AddNetPressIdentity(identity =>
    {
        identity.KeysDirectory = Path.Combine(dataDirectory, "keys");
        identity.AllowInsecureOAuth = builder.Configuration.GetValue<bool>("Identity:AllowInsecureOAuth");
        identity.AuthCacheSeconds = builder.Configuration.GetValue<int>("Identity:AuthCacheSeconds");
        identity.BindOAuthLifetimes(builder.Configuration);
    })
    .AddNetPressJobs(jobs => builder.Configuration.GetSection(JobsOptions.SectionName).Bind(jobs))
    // 媒体要在任务之后：派生尺寸的任务 media.regenerate 登记进任务注册表
    .AddNetPressMedia(builder.Configuration, dataDirectory)
    .AddNetPressMail(mail =>
    {
        builder.Configuration.GetSection(MailOptions.SectionName).Bind(mail);
        // 开发环境没配 SMTP 就把邮件写进数据目录的 mail/（.eml 文件），找回密码之类的流程照样能走通
        if (builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(mail.Host) && string.IsNullOrWhiteSpace(mail.PickupDirectory))
        {
            mail.PickupDirectory = Path.Combine(dataDirectory, "mail");
        }
    })
    .AddNetPressTransfer(transfer => builder.Configuration.GetSection(TransferOptions.SectionName).Bind(transfer))
    // 站点管理员自己的翻译表放数据目录的 languages/（{域}-{语言}.po），盖过程序集与插件自带的
    .AddNetPressLocalization(localization =>
    {
        builder.Configuration.GetSection(LocalizationOptions.SectionName).Bind(localization);
        if (string.IsNullOrWhiteSpace(localization.LanguagesDirectory))
        {
            localization.LanguagesDirectory = Path.Combine(dataDirectory, "languages");
        }
    })
    .AddNetPressApi()
    .AddNetPressAdmin(admin => admin.OpenverseMaxBytes = builder.Configuration.GetValue("Admin:EnableOpenverseMediaCategory", true)
        ? builder.Configuration.GetValue("Media:MaxSize", new MediaOptions().MaxSize) : 0);

builder.Services.AddHealthChecks()
    .AddCheck<ShellHealthCheck>("shell");

// 上传或从源装的主题解到数据目录下的 themes/（随部署的 themes/ 在容器里只读、不持久）；配置里没写或写了空串都取默认位置（配置绑定先于这里跑）
builder.Services.Configure<ThemingOptions>(themes =>
{
    if (string.IsNullOrWhiteSpace(themes.InstallDirectory))
    {
        themes.InstallDirectory = Path.Combine(dataDirectory, "themes");
    }
});

if (builder.Environment.IsDevelopment())
{
    // 开发时改模板立即生效
    builder.Services.Configure<NetPress.Theming.ThemingOptions>(static options => options.CacheTemplates = false);
}

var app = builder.Build();
app.UseNetPressErrors();
app.Use(static (context, next) =>
{
    context.Response.OnStarting(static state =>
    {
        var headers = ((HttpContext)state).Response.Headers;
        headers.TryAdd("X-Content-Type-Options", "nosniff");
        headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
        return Task.CompletedTask;
    }, context);
    return next();
});

// 宿主端点：健康检查与受控状态页；其余请求（含 /）由 Shell 中间件交给当前 Shell 的管线，前端控制器按主题渲染
app.MapHealthChecks("/health");
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Host:ExposeStatusPage"))
{
    app.MapGet("/_np/hello", (IDatabaseProvider provider, ShellHost shellHost) =>
        Results.Content(HelloPage.Render(provider.Name, dataDirectory, shellHost), "text/html; charset=utf-8"));
}
app.UseNetPressShell();

app.Run();

/// <summary>供集成测试的 <c>WebApplicationFactory</c> 引用。</summary>
public partial class Program
{
}

internal sealed class ShellHealthCheck(ShellHost shells, ILogger<ShellHealthCheck> logger) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!shells.IsReady)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Shell 尚未完成初始化"));
        }

        var contributions = SiteHealthEvaluator.CollectFromHost(shells, logger);
        var degraded = contributions.Where(static item => item.Status == SiteHealthStatus.Degraded).ToArray();
        if (degraded.Length > 0)
        {
            Dictionary<string, object> data = new(StringComparer.Ordinal);
            foreach (var item in degraded)
            {
                data[item.Id] = item.ErrorCode ?? "degraded";
            }

            return Task.FromResult(HealthCheckResult.Degraded("部分可选组件处于降级状态", data: data));
        }

        return Task.FromResult(HealthCheckResult.Healthy("Shell 已就绪"));
    }
}
