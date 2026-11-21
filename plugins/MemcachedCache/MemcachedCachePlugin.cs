using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetPress.Caching;
using NetPress.Settings;
using NetPress.Shells;

namespace NetPress.Plugins.MemcachedCache;

/// <summary>为本站登记可替换的 Memcached 对象和输出存储。</summary>
public sealed class MemcachedCachePlugin : Plugin
{
    internal const string Id = "netpress.memcached-cache";
    private const string Objects = "core.memcached";
    private const string Pages = "memcached";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<MemcachedSettings>();
        services.AddSingleton<MemcachedBackend>();
        services.AddSingleton<IHostedService, MemcachedSettingsWatcher>();
        services.AddKeyedSingleton<IDistributedCache, MemcachedObjectCache>(Objects);
        services.AddKeyedSingleton<IOutputCacheStore, MemcachedPageCache>(Pages);
        services.AddSingleton(sp => new CacheStoreRegistration<IDistributedCache>(Objects, sp.GetRequiredService<MemcachedBackend>().IsConfigured));
        services.AddSingleton(sp => new CacheStoreRegistration<IOutputCacheStore>(Pages, sp.GetRequiredService<MemcachedBackend>().IsConfigured));
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        MemcachedAdmin.Register(shell);
        shell.Hooks.On(ShellHooks.Ready, static (_, context) =>
            new ValueTask(context.Services.GetRequiredService<MemcachedBackend>().RefreshAsync(context.CancellationToken)), id: "load-connection");
        shell.Hooks.On(SettingsHooks.Changed.For(MemcachedSettings.Key), static (_, context) =>
            new ValueTask(context.Services.GetRequiredService<MemcachedBackend>().RefreshAsync(context.CancellationToken)), id: "change-connection");
    }

    /// <inheritdoc />
    public override Task OnDeactivatingAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 旧 Shell 的在途操作仍留在上一代。
        context.Services.GetRequiredService<MemcachedBackend>().StopRefreshing();
        return context.Services.GetRequiredService<MemcachedSettings>().RotateAsync(context.CancellationToken);
    }
}
