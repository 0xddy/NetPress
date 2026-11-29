using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Assets;
using NetPress.Kernel.Http;

namespace NetPress.Theming.Assets;

/// <summary>
/// 本页的资源输出：把 <c>Always</c> 的与排队的句柄按依赖展开成有序列表，<c>{% head %}</c> 输出样式、import map、模块与头部脚本，
/// <c>{% footer %}</c> 输出页脚脚本；内联片段都带 nonce。完整页面先保留资源输出位置，布局和区域渲染完毕后统一解析队列。
/// </summary>
public sealed class PageAssets(IAssetRegistry registry, AssetQueue queue)
{
    private readonly ILogger _logger = queue.Logger;
    private bool _deferred;
    private bool _omitScripts;
    private Dictionary<string, string>? _links;

    internal void DeferOutput() => _deferred = true;

    internal void OmitScripts() => _omitScripts = true;

    internal async Task PrepareLinksAsync(HttpContext http, CancellationToken token)
    {
        if (http.RequestServices.GetService<HostedAssetDelivery>() is { } delivery)
            _links = await delivery.LinksAsync(http, Resolve().Ordered, token);
    }

    internal string CompleteOutput(string html)
    {
        _deferred = false;
        using var head = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using var footer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        if (html.Contains(HeadMarker, StringComparison.Ordinal))
            WriteHead(head);
        if (html.Contains(FooterMarker, StringComparison.Ordinal))
            WriteFooter(footer);
        return html.Replace(HeadMarker, head.ToString(), StringComparison.Ordinal)
            .Replace(FooterMarker, footer.ToString(), StringComparison.Ordinal);
    }

    private string HeadMarker => "<!--np-assets-head:" + Nonce + "-->";
    private string FooterMarker => "<!--np-assets-footer:" + Nonce + "-->";

    /// <summary>本次请求的队列。</summary>
    public AssetQueue Queue => queue;

    /// <summary>本次请求的 CSP 随机数。</summary>
    public string Nonce => queue.Nonce;

    /// <summary>按依赖顺序解析出要输出的资源（依赖在前，去重），以及哪些是「根」（显式排队或 <c>Always</c>）。</summary>
    /// <returns>有序资源与根句柄集合。</returns>
    public (IReadOnlyList<AssetDefinition> Ordered, IReadOnlySet<string> Roots) Resolve()
    {
        var roots = new List<string>();
        foreach (var asset in registry.All)
        {
            if (asset.Always && !queue.IsDequeued(asset.Handle))
            {
                roots.Add(asset.Handle);
            }
        }

        foreach (var handle in queue.Handles)
        {
            if (!roots.Contains(handle, StringComparer.Ordinal))
            {
                roots.Add(handle);
            }
        }

        var ordered = new List<AssetDefinition>();
        var done = new Dictionary<string, bool>(StringComparer.Ordinal);
        var visiting = new List<string>();
        foreach (var handle in roots)
        {
            Visit(handle, ordered, done, visiting);
        }

        return (ordered, new HashSet<string>(roots, StringComparer.Ordinal));
    }

    /// <summary>输出头部：样式、内联样式、import map、模块预载与模块脚本、头部脚本、头部内联脚本。</summary>
    /// <param name="writer">输出。</param>
    public void WriteHead(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (_deferred)
        {
            writer.Write(HeadMarker);
            return;
        }
        var (ordered, roots) = Resolve();
        foreach (var asset in ordered.Where(static a => a.Kind == AssetKind.Style))
        {
            writer.Write("<link rel=\"stylesheet\" id=\"");
            writer.Write(asset.Handle);
            writer.Write("-css\" href=\"");
            writer.Write(WebUtility.HtmlEncode(ResolvedHref(asset)));
            writer.Write('"');
            if (!string.IsNullOrEmpty(asset.Media))
            {
                writer.Write(" media=\"");
                writer.Write(WebUtility.HtmlEncode(asset.Media));
                writer.Write('"');
            }

            WriteAttributes(writer, asset);
            writer.Write(">\n");
        }

        foreach (var css in queue.InlineStyles)
        {
            writer.Write("<style nonce=\"");
            writer.Write(Nonce);
            writer.Write("\">");
            writer.Write(css.Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase));
            writer.Write("</style>\n");
        }

        if (_omitScripts)
        {
            return;
        }

        var modules = ordered.Where(static a => a.Kind == AssetKind.Module).ToList();
        if (modules.Count > 0)
        {
            writer.Write("<script type=\"importmap\" nonce=\"");
            writer.Write(Nonce);
            writer.Write("\">");
            writer.Write(ImportMap(modules));
            writer.Write("</script>\n");
            foreach (var module in modules.Where(m => !roots.Contains(m.Handle)))
            {
                writer.Write("<link rel=\"modulepreload\" href=\"");
                writer.Write(WebUtility.HtmlEncode(ResolvedHref(module)));
                writer.Write("\">\n");
            }

            foreach (var module in modules.Where(m => roots.Contains(m.Handle)))
            {
                var href = ResolvedHref(module);
                writer.Write("<script type=\"module\" id=\"");
                writer.Write(module.Handle);
                writer.Write("-js\" src=\"");
                writer.Write(WebUtility.HtmlEncode(href));
                writer.Write('"');
                if (UrlSafety.IsLocal(href) && !module.Attributes.Keys.Any(static key => string.Equals(key, "nonce", StringComparison.OrdinalIgnoreCase)))
                {
                    writer.Write(" nonce=\"");
                    writer.Write(Nonce);
                    writer.Write('"');
                }

                WriteAttributes(writer, module);
                writer.Write("></script>\n");
            }
        }

        foreach (var script in ordered.Where(static a => a.Kind == AssetKind.Script && a.InHead))
        {
            WriteScript(writer, script);
        }

        foreach (var (js, inHead) in queue.InlineScripts)
        {
            if (inHead)
            {
                WriteInlineScript(writer, js);
            }
        }
    }

    /// <summary>输出页脚：页脚脚本与页脚内联脚本。</summary>
    /// <param name="writer">输出。</param>
    public void WriteFooter(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (_deferred)
        {
            writer.Write(FooterMarker);
            return;
        }

        if (_omitScripts)
        {
            return;
        }
        var (ordered, _) = Resolve();
        foreach (var script in ordered.Where(static a => a.Kind == AssetKind.Script && !a.InHead))
        {
            WriteScript(writer, script);
        }

        foreach (var (js, inHead) in queue.InlineScripts)
        {
            if (!inHead)
            {
                WriteInlineScript(writer, js);
            }
        }
    }

    /// <summary>带版本参数的地址。</summary>
    /// <param name="asset">资源。</param>
    /// <returns>地址。</returns>
    public static string Href(AssetDefinition asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return string.IsNullOrEmpty(asset.Version) ? asset.Url : asset.Url + (asset.Url.Contains('?') ? '&' : '?') + "v=" + Uri.EscapeDataString(asset.Version);
    }

    private string ResolvedHref(AssetDefinition asset) => _links?.GetValueOrDefault(asset.Handle) ?? Href(asset);

    private string ImportMap(IEnumerable<AssetDefinition> modules)
    {
        var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartObject("imports");
            foreach (var module in modules)
            {
                json.WriteString(module.Handle, ResolvedHref(module));
            }

            json.WriteEndObject();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private void WriteScript(TextWriter writer, AssetDefinition script)
    {
        writer.Write("<script id=\"");
        writer.Write(script.Handle);
        writer.Write("-js\" src=\"");
        writer.Write(WebUtility.HtmlEncode(ResolvedHref(script)));
        writer.Write('"');
        WriteAttributes(writer, script);
        writer.Write("></script>\n");
    }

    private void WriteInlineScript(TextWriter writer, string js)
    {
        writer.Write("<script nonce=\"");
        writer.Write(Nonce);
        writer.Write("\">");
        writer.Write(js.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase));
        writer.Write("</script>\n");
    }

    private static void WriteAttributes(TextWriter writer, AssetDefinition asset)
    {
        foreach (var (name, value) in asset.Attributes)
        {
            writer.Write(' ');
            writer.Write(name);
            if (value.Length > 0)
            {
                writer.Write("=\"");
                writer.Write(WebUtility.HtmlEncode(value));
                writer.Write('"');
            }
        }
    }

    private bool Visit(string handle, List<AssetDefinition> ordered, Dictionary<string, bool> done, List<string> visiting)
    {
        if (done.TryGetValue(handle, out var ok))
        {
            return ok;
        }

        if (visiting.Contains(handle, StringComparer.Ordinal))
        {
            ThemingLog.AssetDependencyCycle(_logger, handle, string.Join(" → ", visiting.Append(handle)));
            return false;
        }

        if (registry.Find(handle) is not { } asset)
        {
            return false;
        }

        visiting.Add(handle);
        var resolved = true;
        foreach (var dependency in asset.DependsOn)
        {
            if (registry.Find(dependency) is null)
            {
                ThemingLog.MissingAssetDependency(_logger, handle, dependency);
                resolved = false;
            }
            else if (!Visit(dependency, ordered, done, visiting))
            {
                resolved = false;
            }
        }

        visiting.RemoveAt(visiting.Count - 1);
        done[handle] = resolved;
        if (resolved)
        {
            ordered.Add(asset);
        }

        return resolved;
    }
}
