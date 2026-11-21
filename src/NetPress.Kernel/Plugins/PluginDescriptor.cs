using System.Reflection;
using NetPress.Plugins;
using NuGet.Versioning;

namespace NetPress.Kernel.Plugins;

/// <summary>插件的来源。决定它怎样被加载、能否被卸载、在依赖排序里排在哪一层。</summary>
public enum PluginOrigin
{
    /// <summary>随宿主发布、编译期引用的内置模块：程序集已在默认加载上下文里，不可卸载，排序时在最前。</summary>
    BuiltIn,

    /// <summary>开发目录（<c>Plugins:DevPaths</c>）里的插件：可回收加载上下文，重新编译后热替换。</summary>
    Development,

    /// <summary>从插件包安装到 <c>plugins/{id}/{version}/</c> 的插件（阶段 5）。</summary>
    Installed,

    /// <summary>随应用部署在 <c>bundled-plugins/{id}/</c>，可由用户启停或换用安装版。</summary>
    Bundled,
}

/// <summary>目录里可用的一个插件：清单加上「从哪里、怎样加载」。还没有加载。</summary>
public sealed record PluginDescriptor
{
    /// <summary>清单。</summary>
    public required PluginManifest Manifest { get; init; }

    /// <summary>解析后的版本。</summary>
    public required SemanticVersion Version { get; init; }

    /// <summary>来源。</summary>
    public required PluginOrigin Origin { get; init; }

    /// <summary>插件目录：模板、区块定义、静态资源等约定文件所在的目录。</summary>
    public required string Directory { get; init; }

    /// <summary>已经加载在默认上下文里的程序集（内置模块与测试里的类型插件）；需要动态加载时为 <see langword="null"/>。</summary>
    public Assembly? Assembly { get; init; }

    /// <summary>主程序集路径；<see cref="Assembly"/> 已给出时可为 <see langword="null"/>。</summary>
    public string? AssemblyPath { get; init; }

    /// <summary>入口类；<see langword="null"/> 时从程序集的 <see cref="PluginEntryAttribute"/> 读取。</summary>
    public Type? EntryType { get; init; }

    /// <summary>插件 ID。</summary>
    public string Id => Manifest.Id;

    /// <summary>是否内置模块。</summary>
    public bool IsBuiltIn => Origin == PluginOrigin.BuiltIn;

    /// <summary>内置模块是否加入默认站点描述。</summary>
    internal bool EnabledByDefault { get; init; } = true;

    /// <summary><c>{id}@{version}</c>。</summary>
    public string Key => $"{Id}@{Version}";

    /// <inheritdoc />
    public override string ToString() => $"{Key} ({Origin})";
}

/// <summary>发现插件时遇到的问题（清单不合法、程序集缺失）。不阻止其他插件，但 Shell 构建报错时会带上它，方便定位。</summary>
/// <param name="Path">出问题的目录或文件。</param>
/// <param name="Message">说明。</param>
public sealed record PluginDiscoveryProblem(string Path, string Message);
