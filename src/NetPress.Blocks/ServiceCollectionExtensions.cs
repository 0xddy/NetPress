using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks;

/// <summary>注册区块子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册区块渲染（核心区块的最小渲染器）与保存前的清洗（富文本白名单、区块树）；区块注册表随阶段 7 补全。</summary>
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
        }));
        services.AddSingleton<IShellRegistryContributor, BlockStyleRegistryContributor>();
        return services;
    }
}
