using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Assets;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks;

/// <summary>
/// 渲染管线第七步「资源」的登记端：把每个区块定义的 <see cref="BlockDefinition.Style"/>（前台样式表）与
/// <see cref="BlockDefinition.ViewModule"/>（前台交互模块）登记进资源注册表，并把句柄记到区块注册表上
/// （<see cref="BlockRegistry.AssetHandles"/>）；渲染时 <see cref="CoreBlockRenderer"/> 按区块名取句柄排队，
/// 所以插件写一句 <c>.Assets("x.css")</c> 就够，不用再写 <see cref="AssetHooks.Enqueue"/> 的钩子。
/// </summary>
/// <remarks>
/// <para>
/// 它借用构建的第 7 步（<see cref="IShellThemeContributor"/>「全部插件 <c>Configure</c> 之后、冻结之前」）：
/// 区块定义要等插件登记完才齐，资源注册表又只在构建期可写，这是两头都满足的落点。
/// </para>
/// <para>
/// 句柄是 <c>block.{区块名}.style</c> / <c>block.{区块名}.view</c>，区块名里的 <c>/</c> 换成 <c>.</c>：
/// 资源句柄只许小写字母、数字、点、连字符、下划线，而模块的句柄还要当 import map 的裸说明符用，带 <c>:</c> 会被当成 URL 方案。
/// 同一个文件已经被插件自己登记过（Events 示例的 <c>events.css</c> 就是）时复用那个句柄，不再登记第二条，
/// 这样插件的「活动单页排队」与区块的「出现就排队」撞在一页上也只出一个 <c>&lt;link&gt;</c>（队列按句柄去重）。
/// 登记失败（句柄撞了、路径不合法、插件不在本 Shell 里）只记一条日志并跳过，不让建站失败。
/// </para>
/// </remarks>
internal sealed class BlockAssetContributor : IShellThemeContributor
{
    /// <summary>样式句柄的后缀。</summary>
    internal const string StyleSuffix = "style";

    /// <summary>交互模块句柄的后缀。</summary>
    internal const string ViewSuffix = "view";

    /// <summary>插件静态资源地址前缀（与资源注册表解析出的地址一致，用来认出「同一个文件已经登记过」）。</summary>
    private const string PluginPrefix = "/_plugins/";

    /// <summary>区块的前台资源句柄：<c>block.{区块名}.{后缀}</c>。</summary>
    /// <param name="blockName">区块名。</param>
    /// <param name="suffix"><see cref="StyleSuffix"/> 或 <see cref="ViewSuffix"/>。</param>
    /// <returns>句柄。</returns>
    internal static string Handle(string blockName, string suffix)
    {
        ArgumentNullException.ThrowIfNull(blockName);
        return $"block.{blockName.Replace('/', '.')}.{suffix}";
    }

    /// <inheritdoc />
    public void ConfigureTheme(ShellBuildContext context, HookTableBuilder hooks, RegistrySet registries)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(registries);
        BlockRegistry blocks;
        IAssetRegistry assets;
        try
        {
            // 插件换掉了区块注册表的实现、或者这个 Shell 里没有资源注册表（没装主题子系统）：区块资源这一步跳过
            if (registries.Get<IBlockRegistry>() is not BlockRegistry registry)
            {
                return;
            }

            blocks = registry;
            assets = registries.Get<IAssetRegistry>();
        }
        catch (KeyNotFoundException)
        {
            return;
        }

        var log = context.HostServices.GetService<ILoggerFactory>()?.CreateLogger<BlockRegistry>();
        foreach (var definition in blocks.All)
        {
            var style = Register(definition, definition.Style, AssetKind.Style, StyleSuffix, context, registries, assets, log);
            var view = Register(definition, definition.ViewModule, AssetKind.Module, ViewSuffix, context, registries, assets, log);
            if (style is null && view is null)
            {
                continue;
            }

            blocks.SetAssetHandles(definition.Name, [.. new[] { style, view }.OfType<string>()]);
        }
    }

    /// <summary>登记一条区块资源，返回它的句柄；没写路径、路径不合法或登记失败时为 <see langword="null"/>。</summary>
    private static string? Register(
        BlockDefinition definition,
        string? source,
        AssetKind kind,
        string suffix,
        ShellBuildContext context,
        RegistrySet registries,
        IAssetRegistry assets,
        ILogger? log)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        var path = source.Trim().Replace('\\', '/');
        var plugin = Plugin(context, definition.PluginId);
        string registered;
        string url;
        if (path.StartsWith('/') || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("//", StringComparison.Ordinal))
        {
            // 站内路径或外链：原样登记（核心区块只能这么写——核心没有 wwwroot 版本段）
            registered = path;
            url = path;
        }
        else if (plugin is not null)
        {
            // 定义里写的是相对插件 wwwroot 的路径，注册表要的是 wwwroot/… ，解析出来带插件的版本段
            registered = "wwwroot/" + path.TrimStart('/');
            url = $"{PluginPrefix}{plugin.Id}/{plugin.Version.ToNormalizedString()}/{path.TrimStart('/')}";
        }
        else
        {
            BlocksLog.AssetSkipped(log, definition.Name, path, "相对插件 wwwroot 的路径只有插件登记的区块能用，核心区块请写站内路径");  // i18n: ignore
            return null;
        }

        foreach (var existing in assets.All)
        {
            if (existing.Kind == kind && string.Equals(existing.Url, url, StringComparison.Ordinal))
            {
                // 同一个文件已经有句柄了（插件自己登记的，或同一插件里另一个区块登记的）：复用它，一页只出一条
                return existing.Handle;
            }
        }

        var handle = Handle(definition.Name, suffix);
        var view = plugin is null ? assets : registries.Get<IAssetRegistry>(plugin);
        try
        {
            if (kind == AssetKind.Style)
            {
                view.Style(handle, registered);
            }
            else
            {
                view.Module(handle, registered);
            }
        }
        catch (ArgumentException ex)
        {
            BlocksLog.AssetSkipped(log, definition.Name, path, ex.Message);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            BlocksLog.AssetSkipped(log, definition.Name, path, ex.Message);
            return null;
        }

        BlocksLog.AssetRegistered(log, definition.Name, handle, url);
        return handle;
    }

    /// <summary>定义归属的插件；核心或插件不在本 Shell 里为 <see langword="null"/>。</summary>
    private static PluginContext? Plugin(ShellBuildContext context, string pluginId)
    {
        if (string.IsNullOrEmpty(pluginId) || string.Equals(pluginId, RegistrySet.CorePluginId, StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var plugin in context.Plugins)
        {
            if (string.Equals(plugin.Id, pluginId, StringComparison.Ordinal))
            {
                return plugin;
            }
        }

        return null;
    }
}
