using System.Reflection;
using NuGet.Versioning;

namespace NetPress.Kernel;

/// <summary>宿主的 NetPress 版本，来自内核程序集的信息版本（MinVer 从 git 标签生成）。</summary>
public static class NetPressVersion
{
    /// <summary>完整版本，可能带预发布标签，如 <c>0.1.0-preview.0.5</c>。</summary>
    public static SemanticVersion Current { get; } = Read();

    /// <summary>去掉预发布标签的版本，展示与比较用。核对清单约束用 <see cref="Current"/>，预发布规则由 <see cref="NetPress.Plugins.VersionConstraint"/> 统一处理。</summary>
    public static SemanticVersion Release { get; } = new(Current.Major, Current.Minor, Current.Patch);

    private static SemanticVersion Read()
    {
        var informational = typeof(NetPressVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null && SemanticVersion.TryParse(informational, out var parsed))
        {
            return parsed;
        }

        var version = typeof(NetPressVersion).Assembly.GetName().Version ?? new Version(0, 0, 0);
        return new SemanticVersion(version.Major, version.Minor, Math.Max(version.Build, 0));
    }
}
