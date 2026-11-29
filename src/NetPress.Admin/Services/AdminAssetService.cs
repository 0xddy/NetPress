using System.Text.RegularExpressions;
using NetPress.Assets;
using NetPress.Hooks;

namespace NetPress.Admin.Services;

/// <summary>已完成路径校验与属性清洗的后台全局资源条目。</summary>
/// <param name="Kind">资源类型。</param>
/// <param name="Url">同源站内路径。</param>
/// <param name="Attributes">清洗后的 <c>data-*</c> 属性字典；无属性时为 <see langword="null"/>。</param>
internal sealed record ResolvedAdminAsset(AssetKind Kind, string Url, IReadOnlyDictionary<string, object>? Attributes);

/// <summary>
/// 收集并校验通过 <see cref="AdminHooks.Assets"/> 注入到后台根文档的全局静态资源。
/// 仅对已登录请求生效，拒绝外链、缺失插件 ID 的相对路径与各类编码路径穿越，并只放行合法的 <c>data-*</c> 属性。请求作用域缓存一次结果。
/// </summary>
internal sealed partial class AdminAssetService(IHooks hooks, AdminContext admin, IReadOnlyList<PluginContext> plugins)
{
    private IReadOnlyList<ResolvedAdminAsset>? _assets;

    /// <summary>解析当前后台请求附加的全局资源。</summary>
    public async ValueTask<IReadOnlyList<ResolvedAdminAsset>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_assets is not null)
        {
            return _assets;
        }

        if (!admin.IsAuthenticated || !hooks.HasHandlers(AdminHooks.Assets))
        {
            _assets = [];
            return _assets;
        }

        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        IList<AdminAsset> raw = await hooks.ApplyAsync(AdminHooks.Assets, [], new AdminMenuArgs(admin.Principal, owned), cancellationToken);
        if (raw is null || raw.Count == 0)
        {
            _assets = [];
            return _assets;
        }

        var seen = new HashSet<(AssetKind Kind, string Url)>();
        var resolved = new List<ResolvedAdminAsset>(raw.Count);
        foreach (var item in raw)
        {
            if (item is null || ResolveSafeUrl(item.Source, item.PluginId, plugins) is not { } url)
            {
                continue;
            }

            if (!seen.Add((item.Kind, url)))
            {
                continue;
            }

            resolved.Add(new ResolvedAdminAsset(item.Kind, url, SanitizeAttributes(item.DataAttributes)));
        }

        _assets = resolved;
        return _assets;
    }

    internal static string? ResolveSafeUrl(string? source, string pluginId, IReadOnlyList<PluginContext> plugins)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        var trimmed = source.Trim();
        if (trimmed.Contains('\\', StringComparison.Ordinal) || trimmed.Any(char.IsControl))
        {
            return null;
        }

        var pathPart = trimmed.Split(['?', '#'], 2)[0];
        if (HasUnsafePathSegment(pathPart))
        {
            return null;
        }

        if (trimmed.StartsWith('/'))
        {
            // 禁止协议相对外链（//evil.test/…）。
            if (trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                return null;
            }

            return trimmed;
        }

        // 相对插件 wwwroot 路径必须显式给出非核心插件 ID，禁止静默落回核心后台资源目录或携带协议前缀。
        if (string.IsNullOrWhiteSpace(pluginId)
            || string.Equals(pluginId, "netpress", StringComparison.OrdinalIgnoreCase)
            || pathPart.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        var candidate = AdminModuleUrls.Resolve(trimmed, pluginId, plugins);
        if (candidate is null || !candidate.StartsWith('/') || candidate.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        return HasUnsafePathSegment(candidate.Split(['?', '#'], 2)[0]) ? null : candidate;
    }

    /// <summary>按浏览器 URL 路径规则校验各段：拒绝字面点段、百分号编码点段（如 <c>%2e%2e</c>）及编码斜杠/反斜杠。</summary>
    private static bool HasUnsafePathSegment(string path)
    {
        foreach (var rawSegment in path.Split('/'))
        {
            if (rawSegment is "." or "..")
            {
                return true;
            }

            if (rawSegment.Contains('%', StringComparison.Ordinal))
            {
                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(rawSegment);
                }
                catch (UriFormatException)
                {
                    return true;
                }

                if (decoded is "." or ".."
                    || decoded.Contains('/', StringComparison.Ordinal)
                    || decoded.Contains('\\', StringComparison.Ordinal)
                    || decoded.Any(char.IsControl))
                {
                    return true;
                }

                // 防双重编码（如 %252e%252e）。
                if (decoded.Contains('%', StringComparison.Ordinal))
                {
                    try
                    {
                        var twice = Uri.UnescapeDataString(decoded);
                        if (twice is "." or ".."
                            || twice.Contains('/', StringComparison.Ordinal)
                            || twice.Contains('\\', StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                    catch (UriFormatException)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static Dictionary<string, object>? SanitizeAttributes(IReadOnlyDictionary<string, string>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return null;
        }

        Dictionary<string, object>? cleaned = null;
        foreach (var (key, value) in raw)
        {
            if (string.IsNullOrEmpty(key) || !DataAttributePattern().IsMatch(key))
            {
                continue;
            }

            if (value is null || value.Any(char.IsControl))
            {
                continue;
            }

            cleaned ??= new Dictionary<string, object>(StringComparer.Ordinal);
            cleaned[key] = value;
        }

        return cleaned;
    }

    [GeneratedRegex("^data-[a-z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex DataAttributePattern();
}
