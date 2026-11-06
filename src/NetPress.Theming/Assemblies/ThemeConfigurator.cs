using System.Text.Json;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Themes;

namespace NetPress.Theming.Assemblies;

/// <summary>Shell 构建的第 7 步：父先子后登记主题声明的区块样式，并为有程序集的主题执行 <see cref="Theme.Configure"/>；登记记在主题 ID 名下（钩子完整 ID 是 <c>{主题 ID}.{id}</c>）。</summary>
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
            var plugin = new PluginContext(theme.Id, theme.Version, theme.Directory, IsBuiltIn: false);
            if (theme.Manifest.BlockStyles is { } declared && registries.TryGet<IBlockStyleRegistry>(out var blockStyles, plugin))
                RegisterStyles(declared, blockStyles);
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

    private static void RegisterStyles(JsonElement declared, IBlockStyleRegistry styles)
    {
        if (declared.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("theme.json 的 blockStyles 必须是区块名对应样式数组的对象。");
        foreach (var block in declared.EnumerateObject())
        {
            if (block.Value.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException($"blockStyles.{block.Name} 必须是样式数组。");
            foreach (var item in block.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("label", out var label) || label.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(label.GetString()))
                {
                    throw new InvalidOperationException($"blockStyles.{block.Name} 的每项都须声明 name 和 label 字符串。");
                }
                var key = name.GetString()!;
                // 子主题可以覆盖父主题的同名声明，仍使用现有主题归属与注册表校验。
                styles.RemoveStyle(block.Name, key);
                styles.AddStyle(block.Name, key, label.GetString()!);
            }
        }
    }
}
