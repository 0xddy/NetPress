using System.Net.Sockets;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Shells;
using StackExchange.Redis;

namespace NetPress.Theming;

/// <summary>配置可由任何匿名页面缓存策略选择的宿主存储。</summary>
internal static class PageOutputStores
{
    internal const string Disk = "disk";
    internal const string Redis = "redis";

    public static void Register(IServiceCollection services, IConfiguration? configuration, string? dataDirectory)
    {
        var diskPath = configuration?["Caching:Pages:DiskPath"];
        var diskDirectory = Path.GetFullPath(Path.Combine(string.IsNullOrWhiteSpace(diskPath)
            ? Path.Combine(dataDirectory ?? "data", "cache", "pages") : diskPath, "netpress-output-v1"));
        services.AddSingleton(provider => new DiskPageOutputCacheStore(
            diskDirectory, provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<DiskPageOutputCacheStore>>()));
        var connection = configuration?.GetConnectionString("redis");
        var redisConfigured = !string.IsNullOrWhiteSpace(connection);
        if (redisConfigured)
        {
            services.AddStackExchangeRedisOutputCache(options =>
            {
                options.ConfigurationOptions = ConfigurationOptions.Parse(connection!);
                options.ConfigurationOptions.AbortOnConnectFail = false;
                options.InstanceName = "netpress:page-output:v1:";
            });
            services.AddSingleton(provider => new RedisPageOutputCacheStore(provider.GetRequiredService<IOutputCacheStore>()));
        }

        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, context) =>
        {
            shell.AddSingleton<PublicPageCacheState>();
            shell.AddOutputCache(static options => options.SizeLimit = 32 * 1024 * 1024);
            shell.AddKeyedSingleton<IOutputCacheStore>(Disk, context.HostServices.GetRequiredService<DiskPageOutputCacheStore>());
            if (redisConfigured)
                shell.AddKeyedSingleton<IOutputCacheStore>(Redis, context.HostServices.GetRequiredService<RedisPageOutputCacheStore>());
        }));
    }
}

/// <summary>把 Redis 连接故障转成存储 I/O 故障，供调用方使用一致的回源行为。</summary>
internal sealed class RedisPageOutputCacheStore(IOutputCacheStore store) : IOutputCacheStore
{
    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            return await store.GetAsync(key, cancellationToken);
        }
        catch (Exception error) when (IsConnectionFailure(error))
        {
            throw new IOException("Redis 输出缓存读取失败。", error);
        }
    }

    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        try
        {
            await store.SetAsync(key, value, tags, validFor, cancellationToken);
        }
        catch (Exception error) when (IsConnectionFailure(error))
        {
            throw new IOException("Redis 输出缓存写入失败。", error);
        }
    }

    public async ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
    {
        try
        {
            await store.EvictByTagAsync(tag, cancellationToken);
        }
        catch (Exception error) when (IsConnectionFailure(error))
        {
            throw new IOException("Redis 输出缓存清理失败。", error);
        }
    }

    private static bool IsConnectionFailure(Exception error) => error is RedisException or SocketException or TimeoutException;
}
