using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Media;

/// <summary>注册媒体子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册上传、文件存储与图像处理（阶段 3 补全）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressMedia(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
