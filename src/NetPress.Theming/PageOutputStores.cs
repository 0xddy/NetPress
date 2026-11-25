using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Kernel.Shells;

namespace NetPress.Theming;

/// <summary>配置可由任何匿名页面缓存策略选择的宿主存储。</summary>
internal static class PageOutputStores
{
    internal const string Disk = "disk";

    public static void Register(IServiceCollection services, IConfiguration? configuration, string? dataDirectory)
    {
        var diskPath = configuration?["Caching:Pages:DiskPath"];
        var diskDirectory = Path.GetFullPath(Path.Combine(string.IsNullOrWhiteSpace(diskPath)
            ? Path.Combine(dataDirectory ?? "data", "cache", "pages") : diskPath, "netpress-output-v1"));
        services.AddSingleton(provider => new DiskPageOutputCacheStore(
            diskDirectory, provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<DiskPageOutputCacheStore>>()));

        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, context) =>
        {
            shell.AddSingleton<PublicPageCacheState>();
            shell.AddSingleton<PageTagInvalidationTracker>();
            shell.AddSingleton<IPublicPageCacheInvalidator, PublicPageCacheInvalidator>();
            shell.AddOutputCache(static options => options.SizeLimit = 32 * 1024 * 1024);
            shell.AddKeyedSingleton<IOutputCacheStore>(Disk, context.HostServices.GetRequiredService<DiskPageOutputCacheStore>());
            shell.AddSingleton(new CacheStoreRegistration<IOutputCacheStore>(Disk));
        }));
    }
}
