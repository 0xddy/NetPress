using NuGet.Versioning;

namespace NetPress.Shells;

/// <summary>对某个版本插件的引用。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Version">版本。</param>
public readonly record struct PluginRef(string Id, SemanticVersion Version)
{
    /// <inheritdoc />
    public override string ToString() => $"{Id}@{Version}";
}
