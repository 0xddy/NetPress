using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Kernel.Http;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Liquid;
using NetPress.Rendering;
using NetPress.Themes;
using NetPress.Theming.Assemblies;
using NetPress.Theming.Assets;
using NetPress.Theming.Liquid;
using NetPress.Theming.Packages;
using NetPress.Theming.Preview;
using NetPress.Theming.Views;

namespace NetPress.Theming;

/// <summary>注册主题子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册主题目录（宿主级）、每个 Shell 的主题运行时与 Liquid 页面渲染器，以及主题静态资源的管线。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configuration">配置；给出时绑定 <c>Themes</c> 与 <c>NetPress:Site</c> 两节。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressTheming(this IServiceCollection services, IConfiguration? configuration = null)
        => AddNetPressTheming(services, configuration, null);

    /// <summary>注册主题子系统，以宿主数据目录为磁盘输出缓存的默认根。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configuration">宿主配置。</param>
    /// <param name="dataDirectory">宿主已经解析的数据目录。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressTheming(this IServiceCollection services, IConfiguration? configuration, string? dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<ThemingOptions>();
        services.AddOptions<SiteOptions>();
        if (configuration is not null)
        {
            services.Configure<ThemingOptions>(configuration.GetSection(ThemingOptions.SectionName));
            services.Configure<SiteOptions>(configuration.GetSection(SiteOptions.SectionName));
        }

        var paths = configuration?.GetValue<bool>("Caching:Pages:Enabled") == true
            ? configuration.GetSection("Caching:Pages:Paths").Get<string[]>() : null;
        services.AddSingleton<IShellPipelineContributor>(new PublicPageCachePipeline(paths ?? []));
        PageOutputStores.Register(services, configuration, dataDirectory);
        services.AddSingleton<ThemeDirectory>();
        services.AddSingleton<IShellServiceContributor>(static sp => new DelegateShellServiceContributor((shell, context) =>
        {
            var host = context.HostServices;
            shell.AddSingleton(host.GetRequiredService<ThemeDirectory>().ForShell(context));
            shell.AddSingleton(host.GetRequiredService<ShellHost>());
            shell.AddScoped<IThemePreview, ThemePreviewService>();
            shell.AddSingleton<IThemeCatalog>(static sp => sp.GetRequiredService<ThemeDirectory>());
            shell.AddSingleton<ShellDisposableTracker>();
            // 主题安装器是宿主单例，以实例转进 Shell（同 Api 转 IPluginInstaller）；租约随 Shell 容器释放，安装器靠它知道旧 Shell 何时不再读旧版本目录
            shell.AddSingleton(host.GetRequiredService<IThemeInstaller>());
            shell.AddSingleton<ThemeShellLease>();
            shell.AddSingleton<IThemeScreenshots, ThemeScreenshots>();
            shell.AddSingleton(host.GetRequiredService<IOptions<ThemingOptions>>());
            shell.AddSingleton(host.GetRequiredService<IOptions<SiteOptions>>());
            shell.AddSingleton(shellServices => CreateRuntime(shellServices, context));
            shell.AddSingleton<ITemplateValidator>(static shellServices => new TemplateValidator(shellServices.GetRequiredService<ThemeRuntime>()));
            shell.AddSingleton<Blocks.IBlockTemplateRenderer, LiquidBlockTemplateRenderer>();
            shell.AddSingleton<IThemePalette>(static shellServices => new ThemePalette(shellServices.GetRequiredService<ThemeRuntime>()));
            shell.AddScoped<TemplateOverrideStore>();
            shell.AddScoped<ITemplateOverrideStore>(static shellServices => shellServices.GetRequiredService<TemplateOverrideStore>());
            shell.AddScoped<IThemeFileCatalog, ThemeFileCatalog>();
            shell.AddSingleton<IVisualTemplateSource, VisualTemplateSource>();
            shell.AddScoped<IVisualTemplateStore, VisualTemplateStore>();
            shell.AddScoped<Blocks.INavigationOverlayFiles, NavigationOverlayFiles>();
            shell.AddSingleton<IContentTemplates>(static shellServices => new ContentTemplates(shellServices.GetRequiredService<ThemeRuntime>()));
            shell.AddSingleton<Blocks.IBlockPatternSource>(static shellServices => new ThemePatternSource(shellServices.GetRequiredService<ThemeRuntime>()));
            shell.AddScoped<ISeparatorGlobalStyles, BlockGlobalStyles>();
            shell.AddScoped<IBlockGlobalStyles, BlockGlobalStyles>();
            shell.AddScoped<IBlockGlobalStyleDrafts, BlockGlobalStyles>();
            shell.AddSingleton<IBlockStyleScopes>(static services => services.GetRequiredService<ThemeRuntime>());
            shell.AddSingleton<IThemeTranslations>(static services => services.GetRequiredService<ThemeRuntime>());
            shell.AddScoped<ThemeSettingsStore>();
            shell.AddScoped<IThemeSettingsStore>(static shellServices => shellServices.GetRequiredService<ThemeSettingsStore>());
            shell.AddScoped<IThemeSettingsPreview>(static shellServices => shellServices.GetRequiredService<ThemeSettingsStore>());
            shell.AddScoped<IThemeStyleHistory>(static shellServices => shellServices.GetRequiredService<ThemeSettingsStore>());
            shell.AddScoped<RegionStore>();
            shell.AddScoped<IRegionStore>(static shellServices => shellServices.GetRequiredService<RegionStore>());
            shell.AddScoped<IThemeTemplateParts, ThemeTemplateParts>();
            shell.AddScoped<ContentViewFactory>();
            shell.AddScoped<Comments.ICommentFormRenderer, CommentFormRenderer>();
            shell.AddScoped<CommentReplyAssets>();
            shell.AddScoped<ILoginOutRenderer, LoginOutRenderer>();
            shell.AddScoped<AssetQueue>();
            shell.AddScoped<IAssetQueue>(static shellServices => shellServices.GetRequiredService<AssetQueue>());
            shell.AddSingleton(sp => new HostedAssetDelivery(context, sp.GetRequiredService<IThemeExtensions>()));
            shell.AddScoped<IPageRenderer, FluidPageRenderer>();
        }));
        services.AddSingleton<IShellRegistryContributor, FormRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, AssetRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, LiquidRegistryContributor>();
        services.AddSingleton<ThemeAssemblyLoader>();
        // 主题包：安装器（宿主单例，也是一种包同步器：启动与描述轮询时排在插件之后同步）与删数据
        services.TryAddSingleton<ThemeInstaller>();
        services.TryAddSingleton<IThemeInstaller>(static sp => sp.GetRequiredService<ThemeInstaller>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPackageSynchronizer, IThemeInstaller>(static sp => sp.GetRequiredService<IThemeInstaller>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IThemeDataEraser, ThemeDataEraser>());
        services.AddSingleton<IShellThemeContributor, ThemeConfigurator>();
        services.AddSingleton<IShellPipelineContributor, ThemePreviewPipeline>();
        services.AddSingleton<IShellPipelineContributor, ThemeStylesPipeline>();
        services.AddSingleton<IShellPipelineContributor, HostedAssetPipeline>();
        services.AddSingleton<IShellPipelineContributor, EditorStylesPipeline>();
        services.AddSingleton<IShellPipelineContributor, ThemeContentAssetsPipeline>();
        services.AddSingleton<IShellPipelineContributor, ThemeScreenshotsPipeline>();
        services.AddSingleton<IShellPipelineContributor, ThemeAssetsPipeline>();
        services.AddSingleton<IShellPipelineContributor, PluginAssetsPipeline>();
        return services;
    }

    /// <summary>按站点描述里的主题构建运行时；主题不存在只用核心兜底，不让 Shell 构建失败。</summary>
    private static ThemeRuntime CreateRuntime(IServiceProvider shell, ShellBuildContext context)
    {
        var directory = shell.GetRequiredService<ThemeDirectory>();
        var options = shell.GetRequiredService<IOptions<ThemingOptions>>().Value;
        var logger = shell.GetRequiredService<ILoggerFactory>().CreateLogger("NetPress.Theming");
        var site = shell.GetRequiredService<SiteSnapshotProvider>().Current;

        var extensions = (ThemeExtensionRegistry)shell.GetRequiredService<IThemeExtensions>();
        var chain = extensions.Chain;
        if (chain.Count == 0 && context.Descriptor.Theme is { } themeId)
        {
            ThemingLog.ThemeMissing(logger, themeId, extensions.ChainError ?? $"{Path.Combine(directory.Root, themeId)} 里没有合法的 theme.json");
        }

        var pluginTemplates = context.Plugins.Select(static p => Path.Combine(p.Directory, "templates")).ToArray();
        var runtime = new ThemeRuntime(chain, pluginTemplates, site, options, logger, shell.GetService<ILiquidRegistry>(), extensions.PatternDirectories, shell.GetService<Microsoft.Extensions.Localization.IStringLocalizer>(), shell.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>());
        TemplateOverrideStore.LoadIntoRuntime(shell, runtime);
        ThemeSettingsStore.LoadIntoRuntime(shell, runtime);
        ThemingLog.ThemeLoaded(logger, chain.Count == 0 ? "（无主题）" : string.Join(" → ", chain.Select(static t => $"{t.Id}@{t.AssetVersion}")), runtime.Files.LayerCount);
        return runtime;
    }

    /// <summary>前台表单注册表：核心登记登录、登出，评论模块启用时登记评论表单。</summary>
    private sealed class FormRegistryContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            var forms = new FormRegistry();
            forms.Add("login", "/account/login");
            forms.Add("logout", "/account/logout");
            if (context.Descriptor.Plugins.Any(static p => p.Id == "netpress.comments"))
            {
                forms.Add("comment", "/api/v1/comments/form");
            }

            registries.Add(typeof(IFormRegistry), forms, RegistrySet.CorePluginId);
        }
    }

    /// <summary>资源注册表：先登记主题链的约定资源（父在前：<c>assets/main.css</c> → 句柄为主题 ID 的样式，<c>assets/main.js</c> → <c>{id}-script</c> 页脚脚本，子主题依赖父主题的），插件随后登记自己的。</summary>
    private sealed class AssetRegistryContributor(ThemeDirectory directory) : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            var assets = new AssetRegistry();
            IReadOnlyList<ThemeInfo> chain = [];
            string? chainError = null;
            if (context.Descriptor.Theme is { } themeId)
            {
                try
                {
                    chain = directory.ForShell(context).ResolveChain(themeId);
                }
                catch (InvalidOperationException ex)
                {
                    chainError = ex.Message; // 主题缺失由运行时报告；这里不登记。
                }

                string? parentStyle = null;
                string? parentScript = null;
                foreach (var theme in chain.Reverse())
                {
                    if (File.Exists(Path.Combine(theme.Directory, "assets", "main.css")))
                    {
                        assets.Add(new AssetDefinition { Handle = theme.Id, Kind = AssetKind.Style, Url = ThemeRuntime.AssetUrl(theme, "main.css"), PluginId = RegistrySet.CorePluginId, DependsOn = parentStyle is null ? [] : [parentStyle], Always = true });
                        parentStyle = theme.Id;
                    }

                    if (File.Exists(Path.Combine(theme.Directory, "assets", "main.js")))
                    {
                        var handle = theme.Id + "-script";
                        assets.Add(new AssetDefinition { Handle = handle, Kind = AssetKind.Script, Url = ThemeRuntime.AssetUrl(theme, "main.js"), PluginId = RegistrySet.CorePluginId, DependsOn = parentScript is null ? [] : [parentScript], Always = true });
                        parentScript = handle;
                    }
                }
            }

            registries.Add(typeof(IAssetRegistry), assets, RegistrySet.CorePluginId);
            registries.Add(typeof(IThemeExtensions), new ThemeExtensionRegistry { Chain = chain, ChainError = chainError }, RegistrySet.CorePluginId);
        }
    }

    /// <summary>Liquid 扩展注册表：插件与主题程序集登记过滤器与标签。</summary>
    private sealed class LiquidRegistryContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context) => registries.Add(typeof(ILiquidRegistry), new LiquidRegistry(), RegistrySet.CorePluginId);
    }

    /// <summary>插件静态资源：<c>/_plugins/{id}/{version}/…</c> → 插件目录下的 <c>wwwroot/…</c>，长期缓存。只出 <c>wwwroot</c>，程序集与清单不暴露。</summary>
    private sealed class PluginAssetsPipeline : IShellPipelineContributor
    {
        public int Order => 105;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (context.HostServices.GetService<IWebHostEnvironment>() is null)
            {
                return;
            }

            foreach (var plugin in context.Plugins)
            {
                var root = Path.Combine(plugin.Directory, "wwwroot");
                if (!Directory.Exists(root))
                {
                    continue;
                }

                var provider = app.ApplicationServices.GetRequiredService<ShellDisposableTracker>().Track(new PhysicalFileProvider(root));
                app.UseStaticFiles(new StaticFileOptions
                {
                    RequestPath = $"{AssetRegistry.PluginPrefix}{plugin.Id}/{plugin.Version.ToNormalizedString()}",
                    FileProvider = provider,
                    OnPrepareResponse = static ctx => ctx.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable",
                });
            }
        }
    }

    /// <summary>全局样式表：<c>/_themes/_styles/{hash}.css</c> 由当前主题运行时按内容哈希出，长期缓存；哈希不对的 404（旧地址）。</summary>
    public sealed class ThemeStylesPipeline : IShellPipelineContributor
    {
        private const string Prefix = "/_themes/_styles/";

        /// <inheritdoc />
        public int Order => 90;

        /// <summary>某个哈希的样式表地址。</summary>
        /// <param name="hash">内容哈希。</param>
        /// <returns>地址。</returns>
        public static string PathFor(string hash) => Prefix + hash + ".css";

        /// <inheritdoc />
        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            ArgumentNullException.ThrowIfNull(app);
            app.Use(async (http, next) =>
            {
                var path = http.Request.Path.Value ?? "";
                if (!path.StartsWith(Prefix, StringComparison.Ordinal) || !path.EndsWith(".css", StringComparison.Ordinal))
                {
                    await next(http);
                    return;
                }

                // 运行时按需创建（第一次请求时），不在 Shell 构建期取：那时站点快照可能还没装好
                var runtime = http.RequestServices.GetRequiredService<ThemeRuntime>();
                var hash = path[Prefix.Length..^".css".Length];
                if (!runtime.TryGetStylesCss(hash, out var css) || css is null)
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                http.Response.ContentType = "text/css; charset=utf-8";
                var rule = await PublicResponseDelivery.SelectAsync(http, PublicResponseKind.Asset, http.RequestAborted);
                if (rule is null)
                {
                    http.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
                    await http.Response.WriteAsync(css, http.RequestAborted);
                    return;
                }

                var bytes = Encoding.UTF8.GetBytes(css);
                var tag = rule.ETag ? new EntityTagHeaderValue("\"" + Convert.ToHexStringLower(SHA256.HashData(bytes)) + "\"", isWeak: true) : null;
                var result = Results.File(bytes, http.Response.ContentType, entityTag: tag);
                await PublicResponseDelivery.ExecuteAsync(http, rule, result.ExecuteAsync);
            });
        }
    }

    /// <summary>主题资源：<c>/_themes/{id}/{assetVersion}/…</c> → 主题目录的 <c>assets/…</c>，主题链里每个主题一份，长期缓存（版本段见 <see cref="ThemeInfo.AssetVersion"/>）。</summary>
    private sealed class ThemeAssetsPipeline : IShellPipelineContributor
    {
        public int Order => 100;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            // 静态文件中间件要 IWebHostEnvironment；命令行与测试没有 Web 宿主，也不需要出资源
            if (context.Descriptor.Theme is null || context.HostServices.GetService<IWebHostEnvironment>() is null)
            {
                return;
            }

            var chain = ((ThemeExtensionRegistry)app.ApplicationServices.GetRequiredService<IThemeExtensions>()).Chain;
            foreach (var theme in chain)
            {
                var assets = theme.Path("assets");
                if (!Directory.Exists(assets))
                {
                    continue;
                }

                var provider = app.ApplicationServices.GetRequiredService<ShellDisposableTracker>().Track(new PhysicalFileProvider(assets));
                app.UseStaticFiles(new StaticFileOptions
                {
                    RequestPath = $"/_themes/{theme.Id}/{theme.AssetVersion}",
                    FileProvider = provider,
                    OnPrepareResponse = static ctx => ctx.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable",
                });
            }
        }
    }

    private sealed class ShellDisposableTracker : IDisposable
    {
        private readonly List<IDisposable> _items = [];

        public T Track<T>(T disposable) where T : IDisposable
        {
            _items.Add(disposable);
            return disposable;
        }

        public void Dispose()
        {
            foreach (var item in _items)
            {
                item.Dispose();
            }
            _items.Clear();
        }
    }
}
