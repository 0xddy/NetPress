using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Hooks;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Shells;
using NuGet.Versioning;

namespace NetPress.Blocks.Bindings;

internal sealed class BlockBindingCacheContributor : IShellThemeContributor
{
    public void ConfigureTheme(ShellBuildContext context, HookTableBuilder hooks, RegistrySet registries)
    {
        var core = new PluginContext(RegistrySet.CorePluginId, new SemanticVersion(1, 0, 0), "", IsBuiltIn: true);
        hooks.ForPlugin(core).On(BlockBindingHooks.Changed, static async (change, hook) =>
        {
            var tag = BlockBindingHooks.TagFor(change.Source, change.Dependency);
            hook.Services.GetService<IObjectCache>()?.RemoveByTag(tag);
            if (hook.Services.GetService<IOutputCacheStore>() is { } output)
                await output.EvictByTagAsync(tag, hook.CancellationToken);
        }, priority: HookPriority.Early, id: "binding-output-cache");
    }
}
