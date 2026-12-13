using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Admin.Components;
using NetPress.Admin.Endpoints;
using NetPress.Admin.Services;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin;

/// <summary>注册管理后台。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册后台：菜单与命令面板注册表（每个 Shell 一份，插件 <c>shell.Admin.Menu / Commands</c>）、Blazor（静态 SSR + 交互式服务端，服务与端点都在 Shell 里，
    /// 随 Shell 重建）、NP/UI 的静态资源、以及组装菜单 / 通知 / 命令的请求作用域服务。页面路由在 <c>/admin</c> 下，插件程序集里 <c>@page "/admin/…"</c> 的组件自动参与路由。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configure">选项。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressAdmin(this IServiceCollection services, Action<AdminOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new AdminOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<IShellRegistryContributor, CoreMenuContributor>();
        services.AddSingleton<IShellRegistryContributor, CoreFieldEditorContributor>();
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, context) =>
        {
            var settings = host.GetRequiredService<AdminOptions>();
            shell.AddSingleton(settings);
            // 外壳要的宿主单例：站点运行时、插件状态 / 更新 / 选项、数据库提供者（仪表盘显示）
            shell.AddSingleton(host.GetRequiredService<ShellHost>());
            shell.AddSingleton(host.GetRequiredService<IPluginStateStore>());
            shell.AddSingleton(host.GetRequiredService<IPluginUpdater>());
            shell.AddSingleton(host.GetRequiredService<NetPress.Plugins.IDistributedLock>());
            shell.AddSingleton(host.GetRequiredService<IOptions<PluginOptions>>());
            if (host.GetService<IDatabaseProvider>() is { } database)
            {
                shell.AddSingleton(database);
            }

            // Blazor 的服务要 IConfiguration 与 IWebHostEnvironment：宿主有的内核已转发；命令行与测试里没有，给空的
            shell.TryAddSingleton<IConfiguration>(static _ => new ConfigurationBuilder().Build());
            shell.TryAddSingleton<IWebHostEnvironment>(static sp => new HeadlessWebHostEnvironment(sp.GetService<IHostEnvironment>()));
            // SignalR（交互式电路）要应用生命周期：没有宿主时给一个不会触发的
            shell.TryAddSingleton<IHostApplicationLifetime>(static _ => new HeadlessApplicationLifetime());

            // Blazor：静态 SSR + 交互式服务端；认证状态级联给组件。HTML 编码器放行全部 Unicode（缺省只放行基本拉丁，中文全变实体）
            shell.AddWebEncoders(static encoders => encoders.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));
            shell.AddRazorComponents().AddInteractiveServerComponents();
            shell.AddCascadingAuthenticationState();
            shell.AddSingleton(new AdminPageCatalog(context.PluginAssemblies));
            // 没接翻译子系统的宿主：页面注入的 IStringLocalizer 用源语言翻译器兜底
            shell.TryAddSingleton(I18n.Source);
            shell.TryAddSingleton(I18n.SourceFactory);
            shell.AddSingleton<NpText>();
            shell.AddSingleton<Microsoft.Extensions.Localization.IStringLocalizer<NpText>, NpTextLocalizer>();
            shell.AddScoped(static sp => new AdminNonce(sp.GetService<IHttpContextAccessor>()));
            shell.AddScoped<AdminModuleContextFactory>();
            shell.AddScoped<AdminSettingsTabs>();
            shell.AddScoped<AdminContext>();
            shell.AddScoped<AdminAssetService>();
            shell.AddSingleton<AdminFormats>();
            shell.AddScoped<AdminClock>();
            shell.AddScoped<AdminMenuService>();
            shell.AddScoped<AdminNoticeService>();
            shell.AddScoped<AdminCommandService>();
            shell.AddScoped<DashboardService>();
            shell.AddScoped<ContentListService>();
            shell.AddScoped<PostListMode>();
            shell.AddScoped<DirectoryViewPreferences>();
            shell.AddScoped<ContentTemplatePreferences>();
            shell.AddScoped<ContentEditService>();
            shell.AddScoped<ClassicEditorSelection>();
            shell.AddScoped<AdminSettingsService>();
            shell.AddScoped<PluginListService>();
            shell.AddScoped<PluginInstallService>();
            shell.AddScoped<CommentListService>();
            shell.AddScoped<CommentEditService>();
            shell.AddScoped<TermListService>();
            shell.AddScoped<MediaListService>();
            shell.AddScoped<MediaImageEditService>();
            shell.AddScoped<MenuEditorService>();
            shell.AddScoped<TemplateEditorService>();
            shell.AddScoped<TemplateWorkspaceService>();
            shell.AddScoped<TemplateDraftService>();
            shell.AddScoped<TemplateDesignService>();
            shell.AddScoped<PatternWorkspaceService>();
            shell.AddScoped<ThemeSettingsService>();
            shell.AddScoped<ThemeFontLibrary>();
            shell.AddScoped<RegionAdminService>();
            shell.AddScoped<SiteTemplatePartsService>();
            shell.AddScoped<ThemeListService>();
            shell.AddScoped<ThemeInstallService>();
            shell.AddScoped<TransferService>();
            shell.AddScoped<AdminAuditTrail>();
            shell.AddScoped<RoleListService>();
            shell.AddScoped<ApplicationAdminService>();
            shell.AddScoped<UserAdminActions>();
            shell.AddScoped<UserListService>();
            shell.AddScoped<UserEditService>();
            shell.AddScoped<AccountService>();
            shell.TryAddSingleton<SiteStore>();
            shell.AddScoped<SiteSettingsService>();
            shell.AddScoped<SiteOptionsService>();
            shell.AddScoped<WritingSettingsService>();
            shell.AddScoped<PermalinkSettingsService>();
            shell.AddScoped<SetupService>();
            shell.AddScoped<PluginDetailService>();
            shell.AddScoped<DiagnosticsService>();
            shell.AddScoped<SiteHealthService>();
            shell.AddScoped<AuditListService>();
        }));
        services.AddSingleton<IShellEndpointContributor, AdminEndpoints>();
        services.AddSingleton<IShellEndpointContributor, ApplicationAdminEndpoints>();
        services.AddSingleton<IShellPipelineContributor, StaticAssetsPipeline>();
        services.AddSingleton<IShellPipelineContributor, AdminSecurityHeaders>();
        services.AddSingleton<IShellPipelineContributor, SetupGate>();
        services.AddSingleton<IShellPipelineContributor, ThemeSettingsPreviewPipeline>();
        services.AddSingleton<IShellPipelineContributor, SiteIdentityPreviewPipeline>();
        services.AddSingleton<IShellPipelineContributor, TemplateWorkspacePreviewPipeline>();
        return services;
    }

    /// <summary>核心菜单：分组、仪表盘、媒体、外观、插件、用户、设置、工具（内容类型的项由 <see cref="AdminMenuService"/> 按注册表生成；评论、菜单由各自的模块登记）。注册表本身由内核提供，这里只填核心项。</summary>
    /// <summary>核心字段类型的编辑器：字段类型 → 组件 + 读表单，登记一次，内容字段 / 术语字段 / 设置页共用；插件在 Configure 里可覆盖。</summary>
    private sealed class CoreFieldEditorContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            var editors = registries.Get<IAdminFieldEditorRegistry>();
            editors.Add<Components.Fields.TextFieldEditor>(FieldTypes.Text, AdminFieldReaders.BindingText);
            editors.Add<Components.Fields.TextFieldEditor>(FieldTypes.Email, AdminFieldValue.Text);
            editors.Add<Components.Fields.TextFieldEditor>(FieldTypes.Url, AdminFieldValue.Text);
            editors.Add<Components.Fields.TextFieldEditor>(FieldTypes.Color, AdminFieldValue.Text);
            editors.Add<Components.Fields.TextareaFieldEditor>(FieldTypes.Textarea, AdminFieldReaders.BindingText);
            editors.Add<Components.Fields.TextareaFieldEditor>(FieldTypes.RichText, AdminFieldReaders.BindingText);
            editors.Add<Components.Fields.NumberFieldEditor>(FieldTypes.Integer, AdminFieldValue.WholeNumber);
            editors.Add<Components.Fields.NumberFieldEditor>(FieldTypes.Decimal, AdminFieldValue.Number);
            editors.Add<Components.Fields.FlagFieldEditor>(FieldTypes.Boolean, AdminFieldReaders.Flag);
            editors.Add<Components.Fields.DateTimeFieldEditor>(FieldTypes.DateTime, AdminFieldReaders.DateTime);
            editors.Add<Components.Fields.DateTimeFieldEditor>(FieldTypes.Date, AdminFieldReaders.Date);
            editors.Add<Components.Fields.ChoiceFieldEditor>(FieldTypes.Select, AdminFieldReaders.Choice);
            editors.Add<Components.Fields.MediaFieldEditor>(FieldTypes.Media, AdminFieldReaders.MediaId);
            editors.Add<Components.Fields.LinkFieldEditor>(FieldTypes.Relation, AdminFieldReaders.Link);
        }
    }

    private sealed class CoreMenuContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            var menu = registries.Get<IAdminMenuRegistry>();
            menu.AddGroup(AdminMenuGroups.Content, I18n.Mark("CommandPalette.Content"), 10);
            menu.AddGroup(AdminMenuGroups.Appearance, I18n.Mark("ServiceCollectionExtensions.AppearanceAndExtensions"), 20);
            menu.AddGroup(AdminMenuGroups.Manage, I18n.Mark("ServiceCollectionExtensions.Manage"), 30);

            menu.Add(new AdminMenuItem { Id = AdminMenuIds.Dashboard, Label = I18n.Mark("Dashboard.Dashboard"), Icon = "dashboard", Url = AdminPaths.Root, Group = null, Order = 0 });

            menu.Add(new AdminMenuItem { Id = AdminMenuIds.Media, Label = I18n.Mark("InserterLibrary.Media"), Icon = "media", Group = AdminMenuGroups.Content, Order = 15, Capabilities = [Capabilities.MediaUpload, Capabilities.Content("media", Capabilities.Edit), Capabilities.Content("media", Capabilities.EditOthers)] });
            menu.AddChild(AdminMenuIds.Media, new AdminMenuItem { Id = "media:library", Label = I18n.Mark("Mediapicker.MediaLibrary"), Url = "/admin/media", Order = 10 });
            menu.AddChild(AdminMenuIds.Media, new AdminMenuItem { Id = "media:upload", Label = I18n.Mark("MediaLibrary.AddMediaFiles"), Url = "/admin/media?upload=1", Order = 20, Capabilities = [Capabilities.MediaUpload] });

            menu.Add(new AdminMenuItem { Id = AdminMenuIds.Appearance, Label = I18n.Mark("TypographyPanel.Appearance"), Icon = "appearance", Group = AdminMenuGroups.Appearance, Order = 10, Capabilities = [Capabilities.SiteThemes] });
            menu.AddChild(AdminMenuIds.Appearance, new AdminMenuItem { Id = "themes", Label = I18n.Mark("Catalog.Themes"), Url = "/admin/themes", Order = 10 });
            menu.AddChild(AdminMenuIds.Appearance, new AdminMenuItem { Id = "site-editor", Label = I18n.Mark("SiteEditor.Editor"), Url = AdminPaths.SiteEditor, Order = 15 });
            menu.AddChild(AdminMenuIds.Appearance, new AdminMenuItem { Id = "themes:settings", Label = I18n.Mark("ThemeSettingsPage.ThemeSettings"), Url = AdminPaths.ThemeSettings("current"), Order = 20 });
            menu.AddChild(AdminMenuIds.Appearance, new AdminMenuItem { Id = "site-editor:navigation", Label = I18n.Mark("CommandPalette.Navigation"), Url = "/admin/site-editor/navigation", Order = 30, Capabilities = [Capabilities.SiteThemes] });
            menu.AddChild(AdminMenuIds.Appearance, new AdminMenuItem { Id = "themes:templates", Label = I18n.Mark("Rows.Templates"), Url = AdminPaths.ThemeTemplateWorkspace("current"), Order = 40 });
            menu.AddChild(AdminMenuIds.Appearance, new AdminMenuItem { Id = "themes:regions", Label = I18n.Mark("RegionEditorPage.Area"), Url = AdminPaths.Regions("current"), Order = 50 });

            menu.Add(new AdminMenuItem { Id = AdminMenuIds.Plugins, Label = I18n.Mark("PluginsPanel.Plugins"), Icon = "plugins", Group = AdminMenuGroups.Appearance, Order = 20, Capabilities = [Capabilities.SitePlugins] });
            menu.AddChild(AdminMenuIds.Plugins, new AdminMenuItem { Id = "plugins:installed", Label = I18n.Mark("PluginDetailPage.InstalledPlugins"), Url = "/admin/plugins", Order = 10 });
            menu.AddChild(AdminMenuIds.Plugins, new AdminMenuItem { Id = "plugins:add", Label = I18n.Mark("PluginInstallPage.InstallPlugins"), Url = "/admin/plugins/add", Order = 20 });
            menu.AddChild(AdminMenuIds.Plugins, new AdminMenuItem { Id = "plugins:updates", Label = I18n.Mark("Linkoptions.Update"), Url = AdminPaths.PluginUpdates, Order = 30 });

            menu.Add(new AdminMenuItem { Id = AdminMenuIds.Users, Label = I18n.Mark("PatternsPanel.User"), Icon = "users", Group = AdminMenuGroups.Manage, Order = 10 });
            menu.AddChild(AdminMenuIds.Users, new AdminMenuItem { Id = "users:all", Label = I18n.Mark("ServiceCollectionExtensions.AllUsers"), Url = "/admin/users", Order = 10, Capabilities = [Capabilities.UsersList] });
            menu.AddChild(AdminMenuIds.Users, new AdminMenuItem { Id = "users:new", Label = I18n.Mark("UserEdit.AddUser"), Url = "/admin/users/new", Order = 20, Capabilities = [Capabilities.UsersCreate] });
            menu.AddChild(AdminMenuIds.Users, new AdminMenuItem { Id = "roles", Label = I18n.Mark("AccountPage.Role"), Url = "/admin/roles", Order = 30, Capabilities = [Capabilities.UsersPromote] });
            menu.AddChild(AdminMenuIds.Users, new AdminMenuItem { Id = "account", Label = I18n.Mark("AccountPage.Profile"), Icon = "account", Url = "/admin/account", Order = 40 });
            menu.AddChild(AdminMenuIds.Users, new AdminMenuItem { Id = "users:applications", Label = I18n.Mark("Linktoolbar.Apply"), Url = "/admin/applications", Order = 50 });

            menu.Add(new AdminMenuItem { Id = AdminMenuIds.Settings, Label = I18n.Mark("CommandPalette.Settings"), Icon = "settings", Group = AdminMenuGroups.Manage, Order = 30, Capabilities = [Capabilities.SiteSettings] });
            menu.AddChild(AdminMenuIds.Settings, new AdminMenuItem { Id = "settings:site", Label = I18n.Mark("ServiceCollectionExtensions.General"), Url = "/admin/settings", Order = 10 });
            // 设置下的顺序照 WordPress：常规 10、撰写 20（AdminMenuService 按分类法有没有默认术语决定出不出）、阅读 30、讨论 40、媒体 50、固定链接 60、隐私 70；声明式设置页 100 起
            menu.AddChild(AdminMenuIds.Settings, new AdminMenuItem { Id = "settings:reading", Label = I18n.Mark("ServiceCollectionExtensions.Reading"), Url = AdminPaths.ReadingSettings, Order = 30 });
            menu.AddChild(AdminMenuIds.Settings, new AdminMenuItem { Id = "settings:discussion", Label = I18n.Mark("Rows.Discussion"), Url = AdminPaths.DiscussionSettings, Order = 40 });
            menu.AddChild(AdminMenuIds.Settings, new AdminMenuItem { Id = "settings:media", Label = I18n.Mark("InserterLibrary.Media"), Url = AdminPaths.MediaSettings, Order = 50 });
            menu.AddChild(AdminMenuIds.Settings, new AdminMenuItem { Id = "settings:permalinks", Label = I18n.Mark("AuditWriter.Permalinks"), Url = AdminPaths.PermalinkSettings, Order = 60 });
            menu.AddChild(AdminMenuIds.Settings, new AdminMenuItem { Id = "settings:privacy", Label = I18n.Mark("ServiceCollectionExtensions.Privacy"), Url = AdminPaths.PrivacySettings, Order = 70 });

            menu.Add(new AdminMenuItem { Id = AdminMenuIds.Tools, Label = I18n.Mark("MoreMenu.Tools"), Icon = "tools", Group = AdminMenuGroups.Manage, Order = 20, Capabilities = [Capabilities.SiteDiagnostics, Capabilities.SiteImport, Capabilities.SiteExport] });
            // 工具下按导入、导出、站点健康、审计日志排序。
            menu.AddChild(AdminMenuIds.Tools, new AdminMenuItem { Id = "import", Label = I18n.Mark("ImportPage.Import"), Url = AdminPaths.Import, Order = 2, Capabilities = [Capabilities.SiteImport] });
            menu.AddChild(AdminMenuIds.Tools, new AdminMenuItem { Id = "export", Label = I18n.Mark("ExportPage.Export"), Url = AdminPaths.Export, Order = 4, Capabilities = [Capabilities.SiteExport] });
            menu.AddChild(AdminMenuIds.Tools, new AdminMenuItem { Id = "diagnostics", Label = I18n.Mark("ServiceCollectionExtensions.SiteHealth"), Url = "/admin/diagnostics", Order = 20, Capabilities = [Capabilities.SiteDiagnostics] });
            menu.AddChild(AdminMenuIds.Tools, new AdminMenuItem { Id = "audit", Label = I18n.Mark("AuditLogPage.AuditLog"), Url = "/admin/audit", Order = 30, Capabilities = [Capabilities.SiteDiagnostics] });

            var commands = registries.Get<IAdminCommandRegistry>();
            commands.Add(new AdminCommand { Id = "plugins:check-updates", Label = I18n.Mark("ServiceCollectionExtensions.CheckForPluginUpdates"), Url = AdminPaths.PluginUpdates, Icon = "refresh", Group = I18n.Mark("CommandPalette.Command"), Capabilities = [Capabilities.SitePlugins] });

            var pages = registries.Get<IAdminPageRegistry>();
            pages.Module(new AdminModulePage
            {
                Url = "/admin/search-engines/index",
                Title = I18n.Mark("AdminSettings.SearchIndex"),
                Module = "/_content/NetPress.Admin/pages/search-index.js",
                Style = "/_content/NetPress.Admin/pages/search-index.css",
                Capabilities = [Capabilities.SiteSettings],
                SettingsGroup = AdminSettingsGroups.SearchEngines,
                PluginId = "netpress",
            });
        }
    }

    /// <summary>把后台的 Razor 组件端点（含插件页面）映射进 Shell 的端点表；插件页面路由不在 /admin/ 下的改成 404。</summary>
    private sealed class AdminEndpoints(ILogger<AdminPageCatalog> logger, AdminOptions options) : IShellEndpointContributor
    {
        public int Order => 100;

        public void Map(IEndpointRouteBuilder endpoints, ShellBuildContext context)
        {
            var catalog = endpoints.ServiceProvider.GetRequiredService<AdminPageCatalog>();
            foreach (var rejected in catalog.Rejected)
            {
                AdminLog.PluginPageRejected(logger, rejected.ComponentType.FullName ?? rejected.ComponentType.Name, rejected.Route);
            }

            Endpoints.AdminActionEndpoints.Map(endpoints);
            Endpoints.ScreenOptionsEndpoints.Map(endpoints);
            Endpoints.DirectoryViewEndpoints.Map(endpoints);
            Endpoints.ContentEditEndpoints.Map(endpoints);
            Endpoints.PluginActionEndpoints.Map(endpoints);
            Endpoints.CommentActionEndpoints.Map(endpoints);
            Endpoints.UserActionEndpoints.Map(endpoints);
            Endpoints.RoleActionEndpoints.Map(endpoints);
            Endpoints.TermActionEndpoints.Map(endpoints);
            Endpoints.MediaActionEndpoints.Map(endpoints);
            Endpoints.MenuActionEndpoints.Map(endpoints);
            Endpoints.NavigationManagerEndpoints.Map(endpoints);
            Endpoints.AccountActionEndpoints.Map(endpoints);
            Endpoints.ThemeActionEndpoints.Map(endpoints);
            Endpoints.ThemeFontEndpoints.Map(endpoints);
            Endpoints.TemplateActionEndpoints.Map(endpoints);
            Endpoints.TemplateWorkbenchEndpoints.Map(endpoints);
            Endpoints.NavigationDestinationEndpoints.Map(endpoints);
            Endpoints.PatternWorkspaceEndpoints.Map(endpoints);
            Endpoints.DashboardEndpoints.Map(endpoints);
            // 自己发 CSP 时关掉 Blazor 那条 frame-ancestors（它在端点里直接赋值，会盖掉管线里设好的头）；frame-ancestors 由管线补进策略里
            var components = AdminSecurityHeaders.Template(options) is null
                ? endpoints.MapRazorComponents<AdminApp>().AddInteractiveServerRenderMode()
                : endpoints.MapRazorComponents<AdminApp>().AddInteractiveServerRenderMode(static server => server.ContentSecurityFrameAncestorsPolicy = null);
            if (catalog.Assemblies.Count > 0)
            {
                components.AddAdditionalAssemblies([.. catalog.Assemblies]);
            }

            // 收包的两张上传表单（安装插件、安装主题页）：请求体上限按包大小上限放开（Kestrel 缺省 30,000,000 字节，比包上限小）
            var uploadLimit = Endpoints.PackageUploadLimit.For(endpoints.ServiceProvider.GetService<IOptions<PluginOptions>>()?.Value);
            components.Add(builder =>
            {
                var component = builder.Metadata.OfType<ComponentTypeMetadata>().FirstOrDefault()?.Type;
                var route = (builder as RouteEndpointBuilder)?.RoutePattern.RawText;
                if (component is not null && catalog.IsRejected(component, route))
                {
                    builder.RequestDelegate = static http =>
                    {
                        http.Response.StatusCode = StatusCodes.Status404NotFound;
                        return Task.CompletedTask;
                    };
                }

                if (component == typeof(Components.Pages.PluginInstallPage) || component == typeof(Components.Pages.ThemeInstallPage))
                {
                    builder.Metadata.Add(uploadLimit);
                }
            });
        }
    }

    /// <summary>
    /// <c>/admin</c> 下响应的 <c>Content-Security-Policy</c> 头：配了 <see cref="AdminOptions.ContentSecurityPolicy"/> 才发，
    /// <c>{nonce}</c> 换成本次请求的随机数（与页面上每个 <c>&lt;script&gt;</c> 的 <c>nonce</c> 同一个，见 <see cref="AdminNonce"/>）。
    /// 排在静态资源与端点前面。缺省时交互式 Blazor 自己会发一条 <c>frame-ancestors 'self'</c>（防嵌套），配了策略就由
    /// <see cref="AdminEndpoints"/> 关掉它改由这里发，策略里没写 <c>frame-ancestors</c> 时自动补上，别把那层防护丢了。
    /// </summary>
    private sealed class AdminSecurityHeaders(AdminOptions options) : IShellPipelineContributor
    {
        // 必须排在路由与端点（API 子系统的管线，Order 0）前面：端点中间件会吃掉匹配到的请求，排在它后面的一层根本跑不到
        public int Order => -400;

        /// <summary>配好的策略模板（已补 <c>frame-ancestors</c>）；没配为 <see langword="null"/>。</summary>
        public static string? Template(AdminOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.ContentSecurityPolicy is not { Length: > 0 } policy)
            {
                return null;
            }

            return policy.Contains("frame-ancestors", StringComparison.OrdinalIgnoreCase) ? policy : policy.TrimEnd(' ', ';') + "; frame-ancestors 'self'";
        }

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            ArgumentNullException.ThrowIfNull(app);
            if (Template(options) is not { } template)
            {
                return;
            }

            app.Use((http, next) =>
            {
                if (http.Request.Path.StartsWithSegments(AdminPaths.Root, StringComparison.OrdinalIgnoreCase))
                {
                    http.Response.Headers.ContentSecurityPolicy = template.Replace("{nonce}", AdminNonce.For(http), StringComparison.Ordinal);
                }

                return next(http);
            });
        }
    }

    /// <summary>NP/UI 与后台的静态资源（<c>/_content/NetPress.UI/…</c>、<c>/_content/NetPress.Admin/…</c>）：走 Web 宿主的 wwwroot 文件提供者（开发时含引用项目的静态资源）；没有 Web 宿主（测试、命令行）就跳过。</summary>
    private sealed class StaticAssetsPipeline : IShellPipelineContributor
    {
        public int Order => 95;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            if (app.ApplicationServices.GetService<IWebHostEnvironment>() is not { WebRootFileProvider: { } provider } environment)
            {
                return;
            }

            // 静态 Web 资源的组合文件提供者已把引用项目的 wwwroot 挂在 /_content/{包}/ 下，所以不设 RequestPath
            // 开发时每次都回源校验（ETag 304），否则改了 editor.js 浏览器还拿旧的；发布时版本串变了才换
            var cacheControl = environment.IsDevelopment() ? "no-cache" : "public, max-age=604800";
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, ServeUnknownFileTypes = false, OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = cacheControl });
        }
    }
}

/// <summary>没有 Web 宿主时（命令行、测试）给 Blazor 用的空 Web 环境：没有 wwwroot。</summary>
internal sealed class HeadlessWebHostEnvironment(IHostEnvironment? host) : IWebHostEnvironment
{
    public string WebRootPath { get; set; } = "";

    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();

    public string ApplicationName { get; set; } = host?.ApplicationName ?? "NetPress";

    public IFileProvider ContentRootFileProvider { get; set; } = host?.ContentRootFileProvider ?? new NullFileProvider();

    public string ContentRootPath { get; set; } = host?.ContentRootPath ?? AppContext.BaseDirectory;

    public string EnvironmentName { get; set; } = host?.EnvironmentName ?? Environments.Production;
}

/// <summary>没有宿主时的应用生命周期：三个令牌都不会触发，<see cref="StopApplication"/> 什么也不做。</summary>
internal sealed class HeadlessApplicationLifetime : IHostApplicationLifetime
{
    public CancellationToken ApplicationStarted => CancellationToken.None;

    public CancellationToken ApplicationStopping => CancellationToken.None;

    public CancellationToken ApplicationStopped => CancellationToken.None;

    public void StopApplication()
    {
    }
}

internal static partial class AdminLog
{
    [LoggerMessage(EventId = 601, Level = LogLevel.Warning, Message = "插件页面 {Component} 的路由「{Route}」不在 /admin/ 下，不予映射")]
    public static partial void PluginPageRejected(ILogger logger, string component, string route);

    [LoggerMessage(EventId = 603, Level = LogLevel.Warning, Message = "删除暂存的导入文件 {Path} 失败，留给系统临时目录清理")]
    public static partial void ImportCleanupFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 602, Level = LogLevel.Warning, Message = "JS 应用页「{Url}」的模块地址「{Module}」解析不出来：插件 {PluginId} 不在当前站点运行时里")]
    public static partial void ModuleUnresolved(ILogger logger, string url, string pluginId, string module);
}
