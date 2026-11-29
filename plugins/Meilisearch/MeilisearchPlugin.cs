using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Hooks;
using NetPress.Search;
using NetPress.Settings;
using NetPress.Shells;

namespace NetPress.Plugins.Meilisearch;

/// <summary>官方 Meilisearch 外部全文搜索引擎适配器插件入口。</summary>
public sealed class MeilisearchPlugin : Plugin
{
    internal const string Id = "netpress.meilisearch";
    internal const string Manage = "meilisearch:manage";
    internal const string AdminPath = "/admin/search-engines/meilisearch";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);

        services.AddSingleton<MeilisearchRuntimeState>();
        services.TryAddSingleton<IMeilisearchHttpSender, DefaultMeilisearchHttpSender>();
        services.AddSingleton<MeilisearchApiClient>();
        services.AddScoped<MeilisearchSettings>();
        services.AddScoped<MeilisearchSearchProvider>();
        services.AddScoped<ISearchProvider>(static sp => sp.GetRequiredService<MeilisearchSearchProvider>());
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        MeilisearchAdmin.Register(shell);

        shell.Hooks.On(
            ShellHooks.Ready,
            static async (_, context) =>
            {
                var store = context.Services.GetRequiredService<MeilisearchSettings>();
                await store.ReadAsync(context.CancellationToken);
            },
            priority: HookPriority.Early,
            id: "warm-meilisearch-settings");

        shell.Hooks.On(
            SettingsHooks.Changed.For(MeilisearchSettings.Key),
            static async (_, context) =>
            {
                var store = context.Services.GetRequiredService<MeilisearchSettings>();
                await store.ReadAsync(context.CancellationToken);
            },
            id: "refresh-meilisearch-settings");
    }
}
