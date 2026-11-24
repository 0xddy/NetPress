using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Plugins;
using NuGet.Versioning;

namespace NetPress.Kernel.Plugins;

/// <summary>插件来源：内置模块、随附插件、开发目录、已安装的包。目录在每次构建 Shell 前刷新。</summary>
public interface IPluginSource
{
    /// <summary>来源名，诊断用。</summary>
    string Name { get; }

    /// <summary>发现这个来源里的全部插件。</summary>
    /// <param name="problems">发现过程中遇到的问题写到这里。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>插件描述。</returns>
    ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken);
}

/// <summary>
/// 编译期引用的内置模块：清单由插件构建 SDK 嵌入在程序集里（逻辑名 <c>plugin.json</c>），入口类来自源生成的
/// <see cref="PluginEntryAttribute"/>。程序集已在默认加载上下文里，不经过 <see cref="PluginLoadContext"/>。
/// </summary>
public sealed class AssemblyPluginSource(IReadOnlyList<Assembly> assemblies) : IPluginSource
{
    internal bool EnabledByDefault { get; init; } = true;

    /// <inheritdoc />
    public string Name => "built-in";

    /// <summary>读取程序集里嵌入的清单并描述它。</summary>
    /// <param name="assembly">内置模块程序集。</param>
    /// <returns>插件描述。</returns>
    /// <exception cref="PluginLoadException">程序集没有嵌入清单或入口特性。</exception>
    public static PluginDescriptor Describe(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var manifest = ReadEmbeddedManifest(assembly) ?? throw new PluginLoadException($"程序集 {assembly.GetName().Name} 没有嵌入 plugin.json，不是用 NetPress.Plugin.Sdk 构建的插件");
        var entry = assembly.GetCustomAttribute<PluginEntryAttribute>() ?? throw new PluginLoadException($"程序集 {assembly.GetName().Name} 没有 [PluginEntry] 特性：找不到 Plugin 子类，或者没有启用 SDK 的源生成器");
        return new PluginDescriptor
        {
            Manifest = manifest,
            Version = SemanticVersion.Parse(manifest.Version),
            Origin = PluginOrigin.BuiltIn,
            Directory = DirectoryOf(assembly),
            Assembly = assembly,
            EntryType = entry.PluginType,
        };
    }

    /// <summary>读取程序集里嵌入的清单；没有嵌入时为 <see langword="null"/>。</summary>
    /// <param name="assembly">程序集。</param>
    /// <returns>清单。</returns>
    public static PluginManifest? ReadEmbeddedManifest(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        using var stream = assembly.GetManifestResourceStream("plugin.json");
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return PluginManifest.Parse(reader.ReadToEnd());
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var result = new List<PluginDescriptor>(assemblies.Count);
        foreach (var assembly in assemblies)
        {
            try
            {
                result.Add(Describe(assembly) with { EnabledByDefault = EnabledByDefault });
            }
            catch (Exception ex) when (ex is PluginLoadException or PluginManifestException)
            {
                problems.Add(new PluginDiscoveryProblem(assembly.GetName().Name ?? assembly.ToString(), ex.Message));
            }
        }

        return ValueTask.FromResult<IReadOnlyList<PluginDescriptor>>(result);
    }

    internal static string DirectoryOf(Assembly assembly)
    {
        var location = assembly.Location;
        return string.IsNullOrEmpty(location) ? AppContext.BaseDirectory : Path.GetDirectoryName(location) ?? AppContext.BaseDirectory;
    }
}

/// <summary>
/// 以类型给出的插件，测试夹具用：程序集嵌入了清单就用它，否则按类型名合成一份（ID 为 <c>netpress.tests.{kebab-case}</c>）。
/// 当作内置模块处理：不经过加载上下文，排序时在最前。
/// </summary>
public sealed class TypePluginSource(IList<TypePluginSource.Entry> entries) : IPluginSource
{
    /// <summary>一个类型插件：入口类，可选的显式清单，当作哪种来源。</summary>
    /// <param name="Type">入口类，<see cref="Plugin"/> 的非抽象子类。</param>
    /// <param name="Manifest">显式清单；为 <see langword="null"/> 时用嵌入清单或合成清单。</param>
    /// <param name="Origin">当作哪种来源；缺省为内置模块。标成 <see cref="PluginOrigin.Development"/> 的不进安全模式描述。</param>
    public sealed record Entry(Type Type, PluginManifest? Manifest = null, PluginOrigin Origin = PluginOrigin.BuiltIn)
    {
        /// <summary>从类型隐式转换。</summary>
        /// <param name="type">入口类。</param>
        public static implicit operator Entry(Type type) => new(type);

        /// <summary>从类型转换。</summary>
        /// <param name="type">入口类。</param>
        /// <returns>条目。</returns>
        public static Entry FromType(Type type) => new(type);
    }

    /// <summary>条目，可在创建后增删；下次刷新目录时生效。</summary>
    public IList<Entry> Entries => entries;

    /// <inheritdoc />
    public string Name => "types";

    /// <summary>描述一个类型插件。</summary>
    /// <param name="entry">类型与可选清单。</param>
    /// <returns>插件描述。</returns>
    public static PluginDescriptor Describe(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var type = entry.Type;
        if (type.IsAbstract || !typeof(Plugin).IsAssignableFrom(type))
        {
            throw new PluginLoadException($"{type} 不是 Plugin 的非抽象子类");
        }

        var manifest = entry.Manifest;
        if (manifest is null)
        {
            var embedded = type.Assembly.GetCustomAttribute<PluginEntryAttribute>()?.PluginType == type ? AssemblyPluginSource.ReadEmbeddedManifest(type.Assembly) : null;
            manifest = embedded ?? Synthesize(type);
        }
        else
        {
            manifest.Validate();
        }

        return new PluginDescriptor
        {
            Manifest = manifest,
            Version = SemanticVersion.Parse(manifest.Version),
            Origin = entry.Origin,
            Directory = AssemblyPluginSource.DirectoryOf(type.Assembly),
            Assembly = type.Assembly,
            EntryType = type,
        };
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var result = new List<PluginDescriptor>(entries.Count);
        foreach (var entry in entries)
        {
            try
            {
                result.Add(Describe(entry));
            }
            catch (Exception ex) when (ex is PluginLoadException or PluginManifestException)
            {
                problems.Add(new PluginDiscoveryProblem(entry.Type.FullName ?? entry.Type.Name, ex.Message));
            }
        }

        return ValueTask.FromResult<IReadOnlyList<PluginDescriptor>>(result);
    }

    private static PluginManifest Synthesize(Type type)
    {
        var name = type.Name;
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                {
                    builder.Append('-');
                }

                builder.Append(char.ToLowerInvariant(c));
            }
            else if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0 || !char.IsAsciiLetterLower(slug[0]))
        {
            slug = "plugin-" + slug;
        }

        var manifest = new PluginManifest
        {
            Id = "netpress.tests." + slug,
            Name = type.Name,
            Version = "1.0.0",
            Assembly = Path.GetFileName(type.Assembly.Location) is { Length: > 0 } file ? file : type.Assembly.GetName().Name + ".dll",
        };
        manifest.Validate();
        return manifest;
    }
}

/// <summary>
/// 开发目录（<c>Plugins:DevPaths</c>）：每个路径要么本身是插件输出目录（含 <c>plugin.json</c>），
/// 要么是若干插件输出目录的父目录。主程序集还没编译出来的插件记为问题，不阻止其他插件。
/// </summary>
public sealed class DirectoryPluginSource(IOptions<PluginOptions> options, ILogger<DirectoryPluginSource> logger) : IPluginSource
{
    /// <inheritdoc />
    public string Name => "dev-paths";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var result = new List<PluginDescriptor>();
        foreach (var configured in options.Value.DevPaths)
        {
            if (string.IsNullOrWhiteSpace(configured))
            {
                continue;
            }

            var path = Path.GetFullPath(configured);
            if (!Directory.Exists(path))
            {
                problems.Add(new PluginDiscoveryProblem(path, "开发目录不存在"));
                PluginLog.DevPathMissing(logger, path);
                continue;
            }

            if (File.Exists(Path.Combine(path, "plugin.json")))
            {
                await DescribeDirectoryAsync(path, result, problems, cancellationToken);
                continue;
            }

            foreach (var child in Directory.EnumerateDirectories(path).Order(StringComparer.Ordinal))
            {
                if (File.Exists(Path.Combine(child, "plugin.json")))
                {
                    await DescribeDirectoryAsync(child, result, problems, cancellationToken);
                }
            }
        }

        return result;
    }

    /// <summary>描述一个插件输出目录。</summary>
    /// <param name="directory">含 <c>plugin.json</c> 的目录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>插件描述。</returns>
    /// <exception cref="PluginLoadException">主程序集不存在。</exception>
    /// <exception cref="PluginManifestException">清单不合法。</exception>
    public static ValueTask<PluginDescriptor> DescribeDirectoryAsync(string directory, CancellationToken cancellationToken = default)
        => DescribeDirectoryAsync(directory, PluginOrigin.Development, cancellationToken);

    /// <summary>描述一个插件目录，指定来源（开发目录或已安装的包）。</summary>
    /// <param name="directory">目录。</param>
    /// <param name="origin">来源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>插件描述。</returns>
    public static async ValueTask<PluginDescriptor> DescribeDirectoryAsync(string directory, PluginOrigin origin, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        directory = Path.GetFullPath(directory);
        PluginManifest manifest;
        var manifestPath = Path.Combine(directory, "plugin.json");
        await using (var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous))
        {
            manifest = await PluginManifest.LoadAsync(stream, cancellationToken);
        }

        var rootWithSeparator = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        var assemblyPath = Path.GetFullPath(Path.Combine(directory, manifest.Assembly));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!assemblyPath.StartsWith(rootWithSeparator, comparison))
        {
            throw new PluginLoadException($"插件 {manifest.Id} 的主程序集路径 {manifest.Assembly} 超出了插件目录");
        }

        if (!File.Exists(assemblyPath))
        {
            throw new PluginLoadException($"插件 {manifest.Id} 的主程序集 {manifest.Assembly} 不在 {directory}，可能还没有编译");
        }

        return new PluginDescriptor
        {
            Manifest = manifest,
            Version = SemanticVersion.Parse(manifest.Version),
            Origin = origin,
            Directory = directory,
            AssemblyPath = assemblyPath,
        };
    }

    private async ValueTask DescribeDirectoryAsync(string directory, List<PluginDescriptor> result, ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken)
    {
        try
        {
            result.Add(await DescribeDirectoryAsync(directory, cancellationToken));
        }
        catch (Exception ex) when (ex is PluginLoadException or PluginManifestException or IOException or UnauthorizedAccessException)
        {
            problems.Add(new PluginDiscoveryProblem(directory, ex.Message));
            PluginLog.DiscoveryProblem(logger, directory, ex.Message);
        }
    }
}
