using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Caching;
using NetPress.Diagnostics;
using NetPress.Settings;
using NetPress.Shells;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.RedisCache;

/// <summary>为本站登记可替换的 Redis 对象和输出存储，并提供运行期故障强暴露与恢复一致保障。</summary>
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
        services.AddSingleton<RedisHealthContributor>();
        services.AddSingleton<ISiteHealthContributor>(static sp => sp.GetRequiredService<RedisHealthContributor>());
        services.AddSingleton<ICacheStoreHealthProbe>(static sp => sp.GetRequiredService<RedisHealthContributor>());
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
        shell.Hooks.FilterAsync(AdminHooks.Notices, static (notices, args, context) =>
        {
            var canManageRedis = args.Capabilities.Contains(Manage);
            if (!canManageRedis && !args.Capabilities.Contains(Capabilities.SiteSettings))
                return ValueTask.FromResult(notices);

            var backend = context.Services.GetRequiredService<RedisBackend>();
            var snapshot = backend.GetHealthSnapshot();
            if (snapshot.Status != RedisRuntimeStatus.Degraded)
                return ValueTask.FromResult(notices);

            var site = context.Services.GetRequiredService<ISiteInfo>();
            var localizer = context.Services.GetRequiredService<IStringLocalizerFactory>().Create(Id, "");
            var since = snapshot.DegradedSince ?? snapshot.LastFailedAt;
            var sinceText = since is { } dt ? RedisHealthContributor.FormatSiteTime(dt, site) : "—";
            var errorText = snapshot.LastErrorMessageKey is { } msgKey
                ? localizer[msgKey].Value
                : localizer["Unable to reach the Redis server."].Value;
            var endpoint = string.IsNullOrWhiteSpace(snapshot.Host) ? "Redis" : $"{snapshot.Host}:{snapshot.Port}";

            List<AdminNoticeAction> actions = [];
            if (canManageRedis)
                actions.Add(new AdminNoticeAction(localizer["Open Redis settings"].Value, AdminPath));
            if (args.Capabilities.Contains(Capabilities.SiteDiagnostics))
                actions.Add(new AdminNoticeAction(localizer["Site Health"].Value, "/admin/diagnostics"));

            notices.Add(new AdminNotice(
                "redis-cache-degraded",
                AdminNoticeTone.Danger,
                localizer["Redis cache is unreachable and has degraded to origin fallback"].Value,
                localizer["Endpoint {0} has failed {1} consecutive times since {2} ({3}). Page and object operations automatically fall back to origin storage.",
                    endpoint, snapshot.ConsecutiveFailures, sinceText, errorText].Value,
                Dismissible: false,
                Actions: actions));

            return ValueTask.FromResult(notices);
        }, id: "degraded-notice");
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
