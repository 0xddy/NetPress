using System.Reflection;
using System.Runtime.InteropServices;

namespace NetPress.Kernel.Plugins;

/// <summary>
/// 共享程序集白名单：这些程序集由宿主提供，插件加载上下文遇到它们一律回落到默认上下文，保证
/// 插件和宿主看到的是同一个类型。与插件构建 SDK（<c>NetPress.Plugin.Common.targets</c>）里不复制到输出的列表一致。
/// 阶段 0 原型 S1 的结论：EF Core 要共享就必须连同提供者及其原生绑定一起共享。
/// </summary>
public static class SharedAssemblies
{
    /// <summary>前缀（以 <c>.</c> 结尾的只匹配前缀；否则匹配同名或 <c>名.</c> 开头）。</summary>
    public static readonly IReadOnlyList<string> Prefixes =
    [
        "NetPress.Sdk",
        "NetPress.Testing",
        "NetPress.UI",
        "Microsoft.AspNetCore.",
        "Microsoft.Extensions.",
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
        // System.* NuGet 组件也可以由插件私带。只有运行时实际提供的框架程序集共享。
        if (simpleName.StartsWith("System.", StringComparison.Ordinal) &&
            File.Exists(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), simpleName + ".dll")))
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
}
