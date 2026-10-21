using System.Text.RegularExpressions;

namespace NetPress.Plugins;

/// <summary>插件 ID 的规则：反向域名风格、全小写、至少两段，如 <c>acme.events</c>。</summary>
public static partial class PluginId
{
    /// <summary>最大长度。</summary>
    public const int MaxLength = 100;

    /// <summary>判断是否为合法的插件 ID。</summary>
    /// <param name="id">待检查的字符串。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool IsValid([NotNullWhen(true)] string? id)
        => id is not null && id.Length <= MaxLength && Pattern().IsMatch(id);

    [GeneratedRegex(@"^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
