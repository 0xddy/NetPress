using Microsoft.Extensions.Logging;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Themes;

namespace NetPress.Theming.Assemblies;

/// <summary>Shell 构建的第 7 步：主题链里有程序集的主题，父先子后执行 <see cref="Theme.Configure"/>；登记记在主题 ID 名下（钩子完整 ID 是 <c>{主题 ID}.{id}</c>）。</summary>
public sealed class ThemeConfigurator(ThemeDirectory directory, ThemeAssemblyLoader loader, ILogger<ThemeConfigurator> logger) : IShellThemeContributor
{
    /// <inheritdoc />
    public void ConfigureTheme(ShellBuildContext context, HookTableBuilder hooks, RegistrySet registries)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(registries);
        if (context.Descriptor.Theme is not { } themeId)
        {
            return;
        }

        IReadOnlyList<ThemeInfo> chain;
        try
        {
            chain = directory.ForShell(context).ResolveChain(themeId);
        }
        catch (InvalidOperationException)
        {
            return;   // 主题缺失由运行时报告，不让 Shell 构建失败
        }

        foreach (var theme in chain.Reverse())
        {
            Type? entryType;
            try
            {
                entryType = loader.FindEntryType(theme);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or BadImageFormatException or System.Reflection.ReflectionTypeLoadException)
            {
                throw new ShellBuildException(ShellBuildStep.Theme, theme.Id, $"主题 {theme.Id} 的程序集加载失败：{ex.Message}", ex);
            }

            if (entryType is null)
            {
                continue;
            }

            var plugin = new PluginContext(theme.Id, theme.Version, theme.Directory, IsBuiltIn: false);
            var builder = new ThemeBuilder(new ThemeContext(theme.Id, theme.Version, theme.Directory, theme.Manifest.Parent), plugin, hooks.ForPlugin(plugin), registries, theme.AssetVersion);
            try
            {
                var instance = (Theme)(Activator.CreateInstance(entryType) ?? throw new InvalidOperationException($"无法创建 {entryType.FullName}"));
                instance.Configure(builder);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not ShellBuildException)
            {
                throw new ShellBuildException(ShellBuildStep.Theme, theme.Id, $"主题 {theme.Id} 的 Configure 抛出异常：{ex.Message}", ex);
            }

            ThemingLog.ThemeConfigured(logger, theme.Id, entryType.FullName ?? entryType.Name);
        }
    }
}
