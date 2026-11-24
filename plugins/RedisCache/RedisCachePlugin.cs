using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetPress.Caching;
using NetPress.Settings;
using NetPress.Shells;

namespace NetPress.Plugins.RedisCache;

/// <summary>为本站登记可替换的 Redis 对象和输出存储。</summary>
public sealed class RedisCachePlugin : Plugin
{
    internal const string Id = "netpress.redis-cache";
    internal const string Manage = "redis-cache:manage";
    internal const string AdminPath = "/admin/cache-connections/redis";
    private const string Objects = "core.redis";
    private const string Pages = "redis";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<RedisSettings>();
        services.AddSingleton<RedisBackend>();
        services.AddSingleton<IHostedService, RedisSettingsWatcher>();
        services.AddKeyedSingleton<IDistributedCache, RedisObjects>(Objects);
        services.AddKeyedSingleton<IOutputCacheStore, RedisPages>(Pages);
        services.AddSingleton(sp => new CacheStoreRegistration<IDistributedCache>(Objects, sp.GetRequiredService<RedisBackend>().IsConfigured));
        services.AddSingleton(sp => new CacheStoreRegistration<IOutputCacheStore>(Pages, sp.GetRequiredService<RedisBackend>().IsConfigured));
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        RedisAdmin.Register(shell);
        shell.Hooks.On(ShellHooks.Ready, static (_, context) =>
            new ValueTask(context.Services.GetRequiredService<RedisBackend>().RefreshAsync(context.CancellationToken)), id: "load-connection");
        shell.Hooks.On(SettingsHooks.Changed.For(RedisSettings.Key), static (_, context) =>
            new ValueTask(context.Services.GetRequiredService<RedisBackend>().RefreshAsync(context.CancellationToken)), id: "change-connection");
    }

    /// <inheritdoc />
    public override Task OnDeactivatingAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 旧 Shell 的在途操作仍留在上一代。
        context.Services.GetRequiredService<RedisBackend>().StopRefreshing();
        return context.Services.GetRequiredService<RedisSettings>().RotateAsync(context.CancellationToken);
    }
}
