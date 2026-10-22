using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Rendering;
using NetPress.Themes;
using NetPress.Theming.Liquid;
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
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<ThemingOptions>();
        services.AddOptions<SiteOptions>();
        if (configuration is not null)
        {
            services.Configure<ThemingOptions>(configuration.GetSection(ThemingOptions.SectionName));
            services.Configure<SiteOptions>(configuration.GetSection(SiteOptions.SectionName));
        }

        services.AddSingleton<ThemeDirectory>();
        services.AddSingleton<IShellServiceContributor>(static sp => new DelegateShellServiceContributor((shell, context) =>
        {
            var host = context.HostServices;
            shell.AddSingleton(host.GetRequiredService<ThemeDirectory>());
            shell.AddSingleton<IThemeCatalog>(host.GetRequiredService<ThemeDirectory>());
            shell.AddSingleton(host.GetRequiredService<IOptions<ThemingOptions>>());
            shell.AddSingleton(host.GetRequiredService<IOptions<SiteOptions>>());
            shell.AddSingleton(shellServices => CreateRuntime(shellServices, context));
            shell.AddSingleton<ITemplateValidator>(static shellServices => new TemplateValidator(shellServices.GetRequiredService<ThemeRuntime>()));
            shell.AddScoped<ITemplateOverrideStore, TemplateOverrideStore>();
            shell.AddScoped<RegionStore>();
            shell.AddScoped<IRegionStore>(static shellServices => shellServices.GetRequiredService<RegionStore>());
            shell.AddScoped<ContentViewFactory>();
            shell.AddScoped<IPageRenderer, FluidPageRenderer>();
        }));
        services.AddSingleton<IShellRegistryContributor, FormRegistryContributor>();
        services.AddSingleton<IShellPipelineContributor, ThemeAssetsPipeline>();
        return services;
    }

    /// <summary>按站点描述里的主题构建运行时；主题不存在只用核心兜底，不让 Shell 构建失败。</summary>
    private static ThemeRuntime CreateRuntime(IServiceProvider shell, ShellBuildContext context)
    {
        var directory = shell.GetRequiredService<ThemeDirectory>();
        var options = shell.GetRequiredService<IOptions<ThemingOptions>>().Value;
        var logger = shell.GetRequiredService<ILoggerFactory>().CreateLogger("NetPress.Theming");
        var site = shell.GetRequiredService<SiteSnapshotProvider>().Current;

        IReadOnlyList<ThemeInfo> chain = [];
        if (context.Descriptor.Theme is { } themeId)
        {
            try
            {
                chain = directory.ResolveChain(themeId);
                if (chain.Count == 0)
                {
                    ThemingLog.ThemeMissing(logger, themeId, $"{Path.Combine(directory.Root, themeId)} 里没有合法的 theme.json");
                }
            }
            catch (InvalidOperationException ex)
            {
                ThemingLog.ThemeMissing(logger, themeId, ex.Message);
            }
        }

        var pluginTemplates = context.Plugins.Select(static p => Path.Combine(p.Directory, "templates")).ToArray();
        var runtime = new ThemeRuntime(chain, pluginTemplates, site, options, logger);
        TemplateOverrideStore.LoadIntoRuntime(shell, runtime);
        ThemingLog.ThemeLoaded(logger, chain.Count == 0 ? "（无主题）" : string.Join(" → ", chain.Select(static t => $"{t.Id}@{t.Manifest.Version}")), runtime.Files.LayerCount);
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

    /// <summary>主题资源：<c>/_themes/{id}/{version}/…</c> → <c>themes/{id}/assets/…</c>，主题链里每个主题一份，长期缓存。</summary>
    private sealed class ThemeAssetsPipeline(ThemeDirectory directory) : IShellPipelineContributor
    {
        public int Order => 100;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            // 静态文件中间件要 IWebHostEnvironment；命令行与测试没有 Web 宿主，也不需要出资源
            if (context.Descriptor.Theme is not { } themeId || context.HostServices.GetService<IWebHostEnvironment>() is null)
            {
                return;
            }

            IReadOnlyList<ThemeInfo> chain;
            try
            {
                chain = directory.ResolveChain(themeId);
            }
            catch (InvalidOperationException)
            {
                return;
            }

            foreach (var theme in chain)
            {
                var assets = theme.Path("assets");
                if (!Directory.Exists(assets))
                {
                    continue;
                }

                app.UseStaticFiles(new StaticFileOptions
                {
                    RequestPath = $"/_themes/{theme.Id}/{theme.Manifest.Version}",
                    FileProvider = new PhysicalFileProvider(assets),
                    OnPrepareResponse = static ctx => ctx.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable",
                });
            }
        }
    }
}
