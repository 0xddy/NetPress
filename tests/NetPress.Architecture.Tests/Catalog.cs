using System.Reflection;

namespace NetPress.Architecture.Tests;

/// <summary>被检查的程序集清单。按 typeof 强制加载，保证 GetReferencedAssemblies 看到的是真实的元数据引用。</summary>
internal static class Catalog
{
    public static readonly string[] SdkAssemblies = ["NetPress.Sdk", "NetPress.Sdk.Data"];

    /// <summary>后台组件库：像 SDK 一样不引用任何 NetPress 程序集，插件与后台都能引用。</summary>
    public const string UiAssembly = "NetPress.UI";

    public static readonly string[] Subsystems =
    [
        "NetPress.Content",
        "NetPress.Routing",
        "NetPress.Theming",
        "NetPress.Blocks",
        "NetPress.Identity",
        "NetPress.Media",
        "NetPress.Jobs", "NetPress.Mail", "NetPress.Transfer", "NetPress.Localization",
        "NetPress.Api",
        "NetPress.Admin",
    ];

    public static readonly string[] Modules =
    [
        "NetPress.Plugins.AntiSpam",
        "NetPress.Plugins.WebMonitor",
        "NetPress.Plugins.Mailer",
        "NetPress.Plugins.Meilisearch",
        "NetPress.Plugins.QueryMonitor",
        "NetPress.Plugins.Redirection",
        "NetPress.Plugins.RedisCache",
        "NetPress.Plugins.MemcachedCache",
        "NetPress.Plugins.SeoTools",
        "NetPress.Plugins.TurboCache",
        "NetPress.Plugins.WordPressLogin",
        "NetPress.Modules.Posts",
        "NetPress.Modules.Comments",
        "NetPress.Modules.ClassicEditor",
        "NetPress.Modules.Menus",
        "NetPress.Modules.Seo",
        "NetPress.Modules.Feeds",
        "NetPress.Modules.Sitemaps",
        "NetPress.Modules.Search",
        "NetPress.Modules.Webhooks",
        "NetPress.Modules.Mcp",
        "NetPress.Modules.Audit",
        "NetPress.Modules.Notifications",
        "NetPress.Samples.HelloHooks",
        "NetPress.Samples.Events",
        "NetPress.Samples.EventReminders",
        "NetPress.Samples.Forms",
        "NetPress.Samples.Membership",
        "NetPress.Samples.ReadingTime",
        "NetPress.Samples.SeoEnhancements",
    ];

    private static readonly Dictionary<string, Assembly> ByName = new(StringComparer.Ordinal)
    {
        ["NetPress.Plugins.AntiSpam"] = typeof(Plugins.AntiSpam.AntiSpamPlugin).Assembly,
        ["NetPress.Plugins.WebMonitor"] = typeof(Plugins.WebMonitor.WebMonitorPlugin).Assembly,
        ["NetPress.Plugins.Mailer"] = typeof(Plugins.Mailer.MailerPlugin).Assembly,
        ["NetPress.Plugins.Meilisearch"] = typeof(Plugins.Meilisearch.MeilisearchPlugin).Assembly,
        ["NetPress.Plugins.QueryMonitor"] = typeof(Plugins.QueryMonitor.QueryMonitorPlugin).Assembly,
        ["NetPress.Plugins.Redirection"] = typeof(Plugins.Redirection.RedirectionPlugin).Assembly,
        ["NetPress.Plugins.RedisCache"] = typeof(Plugins.RedisCache.RedisCachePlugin).Assembly,
        ["NetPress.Plugins.MemcachedCache"] = typeof(Plugins.MemcachedCache.MemcachedCachePlugin).Assembly,
        ["NetPress.Plugins.SeoTools"] = typeof(Plugins.SeoTools.SeoToolsPlugin).Assembly,
        ["NetPress.Plugins.TurboCache"] = typeof(Plugins.TurboCache.TurboCachePlugin).Assembly,
        ["NetPress.Plugins.WordPressLogin"] = typeof(Plugins.WordPressLogin.WordPressLoginPlugin).Assembly,
        ["NetPress.Sdk"] = typeof(Plugin).Assembly,
        ["NetPress.Sdk.Data"] = typeof(Data.PluginDbContext).Assembly,
        ["NetPress.Kernel"] = typeof(Kernel.ServiceCollectionExtensions).Assembly,
        ["NetPress.Data"] = typeof(Data.NetPressDbContext).Assembly,
        ["NetPress.Data.PostgreSql"] = typeof(Data.PostgreSql.PostgreSqlDatabaseProvider).Assembly,
        ["NetPress.Data.Sqlite"] = typeof(Data.Sqlite.SqliteDatabaseProvider).Assembly,
        ["NetPress.Data.MySql"] = typeof(Data.MySql.MySqlDatabaseProvider).Assembly,
        ["NetPress.Content"] = typeof(Contents.ServiceCollectionExtensions).Assembly,
        ["NetPress.Routing"] = typeof(Routing.ServiceCollectionExtensions).Assembly,
        ["NetPress.Theming"] = typeof(Theming.ServiceCollectionExtensions).Assembly,
        ["NetPress.Blocks"] = typeof(Blocks.ServiceCollectionExtensions).Assembly,
        ["NetPress.Identity"] = typeof(Identity.ServiceCollectionExtensions).Assembly,
        ["NetPress.Media"] = typeof(Media.ServiceCollectionExtensions).Assembly,
        ["NetPress.Jobs"] = typeof(Jobs.ServiceCollectionExtensions).Assembly,
        ["NetPress.Mail"] = typeof(Mail.ServiceCollectionExtensions).Assembly,
        ["NetPress.Transfer"] = typeof(Transfer.ServiceCollectionExtensions).Assembly,
        ["NetPress.Localization"] = typeof(Localization.ServiceCollectionExtensions).Assembly,
        ["NetPress.Api"] = typeof(Api.ServiceCollectionExtensions).Assembly,
        ["NetPress.UI"] = typeof(UI.NpIcons).Assembly,
        ["NetPress.Admin"] = typeof(Admin.ServiceCollectionExtensions).Assembly,
        ["NetPress.Testing"] = typeof(Testing.ShellFixture).Assembly,
        ["NetPress.Modules.Posts"] = typeof(Modules.Posts.PostsPlugin).Assembly,
        ["NetPress.Modules.Comments"] = typeof(Modules.Comments.CommentsPlugin).Assembly,
        ["NetPress.Modules.ClassicEditor"] = typeof(Modules.ClassicEditor.ClassicEditorPlugin).Assembly,
        ["NetPress.Modules.Menus"] = typeof(Modules.Menus.MenusPlugin).Assembly,
        ["NetPress.Modules.Seo"] = typeof(Modules.Seo.SeoPlugin).Assembly,
        ["NetPress.Modules.Feeds"] = typeof(Modules.Feeds.FeedsPlugin).Assembly,
        ["NetPress.Modules.Sitemaps"] = typeof(Modules.Sitemaps.SitemapsPlugin).Assembly,
        ["NetPress.Modules.Search"] = typeof(Modules.Search.SearchPlugin).Assembly,
        ["NetPress.Modules.Webhooks"] = typeof(Modules.Webhooks.WebhooksPlugin).Assembly,
        ["NetPress.Modules.Mcp"] = typeof(Modules.Mcp.McpPlugin).Assembly,
        ["NetPress.Modules.Audit"] = typeof(Modules.Audit.AuditPlugin).Assembly,
        ["NetPress.Modules.Notifications"] = typeof(Modules.Notifications.NotificationsPlugin).Assembly,
        ["NetPress.Samples.HelloHooks"] = typeof(Samples.HelloHooks.HelloHooksPlugin).Assembly,
        ["NetPress.Samples.Events"] = typeof(Samples.Events.EventsPlugin).Assembly,
        ["NetPress.Samples.Events.Contracts"] = typeof(Samples.Events.Contracts.IEventCalendar).Assembly,
        ["NetPress.Samples.EventReminders"] = typeof(Samples.EventReminders.EventRemindersPlugin).Assembly,
        ["NetPress.Samples.Forms"] = typeof(Samples.Forms.FormsPlugin).Assembly,
        ["NetPress.Samples.Membership"] = typeof(Samples.Membership.MembershipPlugin).Assembly,
        ["NetPress.Samples.ReadingTime"] = typeof(Samples.ReadingTime.ReadingTimePlugin).Assembly,
        ["NetPress.Samples.SeoEnhancements"] = typeof(Samples.SeoEnhancements.SeoEnhancementsPlugin).Assembly,
    };

    public static Assembly Get(string name) => ByName[name];

    /// <summary>某程序集直接引用的全部 NetPress.* 程序集名，按序排列。</summary>
    public static string[] NetPressReferences(string name) =>
        [.. Get(name).GetReferencedAssemblies()
            .Select(static r => r.Name!)
            .Where(static n => n.StartsWith("NetPress.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
}
