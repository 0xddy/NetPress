using System.Collections.Frozen;
using System.Reflection;

namespace NetPress.Kernel.Plugins;

/// <summary>
/// 共享程序集由宿主提供，插件加载上下文回落到默认上下文以统一类型。
/// 共享框架程序集与额外的宿主契约均由插件构建 SDK 在打包时排除。
/// </summary>
public static class SharedAssemblies
{
    /// <summary>前缀（以 <c>.</c> 结尾的只匹配前缀；否则匹配同名或 <c>名.</c> 开头）。</summary>
    public static readonly IReadOnlyList<string> Prefixes =
    [
        "NetPress.Sdk",
        "NetPress.Testing",
        "NetPress.UI",
        "Microsoft.Extensions.Caching.Hybrid",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Data.Sqlite",
        "SQLitePCLRaw.",
        "Npgsql",
        "MySql.EntityFrameworkCore",
        "MySql.Data",
        "Fluid",
        "NuGet.Versioning",
        "Microsoft.CodeAnalysis",
        "Microsoft.CSharp",
        "Microsoft.Win32.",
        "Microsoft.JSInterop",
        "Microsoft.Net.Http.Headers",
        "netstandard",
        "mscorlib",
    ];

    private static readonly FrozenSet<string> FrameworkAssemblies = ReadFrameworkAssemblies();

    /// <summary>程序集名是否在白名单里。</summary>
    /// <param name="name">程序集名。</param>
    /// <returns>共享时为 <see langword="true"/>。</returns>
    public static bool IsShared(AssemblyName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return IsShared(name.Name ?? "");
    }

    /// <summary>简单程序集名是否在白名单里。</summary>
    /// <param name="simpleName">不含版本的程序集名。</param>
    /// <returns>共享时为 <see langword="true"/>。</returns>
    public static bool IsShared(string simpleName)
    {
        ArgumentNullException.ThrowIfNull(simpleName);
        if (FrameworkAssemblies.Contains(simpleName))
        {
            return true;
        }
        foreach (var prefix in Prefixes)
        {
            if (prefix.EndsWith('.'))
            {
                if (simpleName.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (simpleName.Equals(prefix, StringComparison.Ordinal) || simpleName.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static FrozenSet<string> ReadFrameworkAssemblies()
    {
        using var reader = new StreamReader(typeof(SharedAssemblies).Assembly.GetManifestResourceStream("NetPress.FrameworkAssemblies.txt")!);
        var names = new List<string>();
        while (reader.ReadLine() is { } name)
        {
            names.Add(name);
        }

        return names.ToFrozenSet(StringComparer.Ordinal);
    }
}
