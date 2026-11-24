using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks;

/// <summary>注册区块子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册区块子系统：每个 Shell 一份区块注册表（核心 18 个区块 + 插件 <c>blocks/*/block.json</c>）与区块样式注册表，
    /// 按定义分发的渲染器，嵌入解析（提供者表是 Shell 单例的列表，开放登记是阶段 8 的事），
    /// 保存前的清洗（富文本白名单、按定义清洗区块树），区块前台资源的自动登记（<see cref="BlockAssetContributor"/>），
    /// 样板（42 第 2 周）：每个 Shell 一份样板注册表（核心分类 + 插件 <c>patterns/*.json</c>）与请求作用域的样板汇总 <see cref="IBlockPatterns"/>，
    /// 以及绑定（42 第 3 周）：每个 Shell 一份绑定数据源注册表（核心的字段 / 内容 / 站点三个数据源）。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressBlocks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(static (shell, _) =>
        {
            shell.AddSingleton<IBlockRenderer, CoreBlockRenderer>();
            shell.AddSingleton<IRichTextSanitizer, RichTextSanitizer>();
            shell.AddSingleton<IBlockSanitizer, BlockSanitizer>();
            shell.AddSingleton<BlocksHttpClient>();
            shell.AddSingleton(EmbedResolver.DefaultProviders);
            shell.AddSingleton<EmbedResolver>();
            shell.AddSingleton<WordPressTvEmbedResolver>();
            shell.AddObjectCacheGroup<WordPressTvEmbedResolver.Video, WordPressTvEmbedResolver.VideoLoader>(WordPressTvEmbedResolver.VideoGroup);
            shell.AddSingleton<ReverbNationEmbedResolver>();
            shell.AddSingleton<VisualEmbedResolver>();
            shell.AddSingleton<PublicationEmbedResolver>();
            shell.AddSingleton<SocialEmbedResolver>();
            shell.AddSingleton<DiscoveredEmbedResolver>();
            shell.AddSingleton<IEmbedPlaybackReader, EmbedPlaybackReader>();
            shell.AddScoped<IEmbedResolver, LocalEmbedResolver>();
            shell.AddScoped<EmbedAssets>();
            shell.AddScoped<FiniteAssets>();
            shell.AddScoped<FileAssets>();
            shell.AddScoped<IShortcodeRuntime, Shortcodes.ShortcodeRuntime>();
            shell.AddScoped<Shortcodes.LegacyMedia>();
            shell.AddSingleton<RssFeedReader>();
            shell.AddScoped<IBlockPatterns, Patterns.BlockPatternCatalog>();
            shell.AddScoped<ImageLightboxAssets>();
            shell.AddScoped<NavigationAssets>();
            shell.AddScoped<QueryNavigationAssets>();
            shell.AddScoped<CategoriesAssets>();
            shell.AddScoped<SearchAssets>();
            shell.AddScoped<FitTextAssets>();
            shell.AddScoped<AudioPlaylistAssets>();
        }));
        services.AddSingleton<IShellRegistryContributor, BlockStyleRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, BlockRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, Shortcodes.ShortcodeRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, Icons.IconRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, Patterns.BlockPatternRegistryContributor>();
        services.AddSingleton<IShellRegistryContributor, Bindings.BlockBindingRegistryContributor>();

        // 管线第七步「资源」：插件登记完区块之后、冻结之前，把定义里的前台样式表与交互模块登记成资源句柄
        services.AddSingleton<IShellThemeContributor, BlockAssetContributor>();
        services.AddSingleton<IShellThemeContributor, Bindings.BlockBindingCacheContributor>();
        services.AddSingleton<IShellThemeContributor, PostTermsVariations>();
        return services;
    }
}
