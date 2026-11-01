using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NetPress.Blocks;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Reflection;
using NetPress.Theming.Liquid;

namespace NetPress.Cli.Reference;

/// <summary>
/// 开发者参考（14「钩子目录」、30 阶段 8 的开发者文档站）：从代码生成 <c>docs/reference/</c> 下的 <c>hooks.json</c> 与四张页面——钩子、注册表、Liquid、区块。
/// 输出是确定的（排序固定、不带时间与版本号、换行一律 <c>\n</c>），所以测试可以重新生成后逐字比对，代码改了参考没跟着改就挂。
/// </summary>
internal static partial class ReferenceWriter
{
    /// <summary>生成的文件名（相对输出目录）。</summary>
    public static IReadOnlyList<string> Files { get; } = ["hooks.json", "hooks.html", "registries.html", "liquid.html", "blocks.html"];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>生成全部文件。</summary>
    /// <param name="hooks">钩子目录。</param>
    /// <returns>文件名 → 内容。</returns>
    public static IReadOnlyDictionary<string, string> Build(IReadOnlyList<HookDescriptor> hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["hooks.json"] = HooksJson(hooks),
            ["hooks.html"] = HooksPage(hooks),
            ["registries.html"] = RegistriesPage(),
            ["liquid.html"] = LiquidPage(),
            ["blocks.html"] = BlocksPage(),
        };
    }

    // ───────── 钩子 ─────────

    private static string HooksJson(IReadOnlyList<HookDescriptor> hooks)
    {
        var json = JsonSerializer.Serialize(new { hooks }, Json);
        return json.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static string HooksPage(IReadOnlyList<HookDescriptor> hooks)
    {
        var html = new StringBuilder();
        var groups = hooks.GroupBy(static h => h.Name.Split('.')[0], StringComparer.Ordinal).OrderBy(static g => g.Key, StringComparer.Ordinal).ToList();
        html.Append("<p>按名字的第一段分组，共 ").Append(hooks.Count).Append(" 个。种类：<strong>事件</strong>（<code>Hooks.On</code> / <code>DoAsync</code>，相当于 <code>add_action</code>）、<strong>过滤</strong>与<strong>异步过滤</strong>（<code>Hooks.Filter</code> / <code>FilterAsync</code>，相当于 <code>add_filter</code>）、<strong>接管</strong>（<code>Hooks.Takeover</code>：第一个给出结果的处理器赢，后面的不再调用）。")
            .Append("带键的钩子用 <code>.For(key)</code> 取槽位（如 <code>ContentHooks.Saved.For(\"post\")</code>），不带键的订阅收到全部。机器可读的同一份在 <a href=\"hooks.json\">hooks.json</a>。</p>\n");
        html.Append("<p>").Append(string.Join(" · ", groups.Select(static g => $"<a href=\"#{Esc(g.Key)}\">{Esc(g.Key)}</a>（{g.Count()}）"))).Append("</p>\n");
        foreach (var group in groups)
        {
            html.Append("\n<h2 id=\"").Append(Esc(group.Key)).Append("\">").Append(Esc(group.Key)).Append("</h2>\n");
            html.Append("<div class=\"tbl-wrap\"><table>\n  <tr><th>钩子</th><th>种类与类型</th><th>说明</th><th>WordPress</th></tr>\n");
            foreach (var hook in group)
            {
                html.Append("  <tr id=\"").Append(Esc(hook.Name)).Append("\"><td><code>").Append(Esc(hook.Name)).Append("</code><br><code>").Append(Esc(hook.Owner + "." + hook.Field)).Append("</code>");
                if (hook.Keyed)
                {
                    html.Append("<br>带键");
                }

                html.Append("</td><td>").Append(KindLabel(hook.Kind)).Append("<br>").Append(Types(hook)).Append("</td><td>").Append(Inline(hook.Summary))
                    .Append("</td><td>").Append(string.Join(" ", hook.WordPress.Select(static w => "<code>" + Esc(w) + "</code>"))).Append("</td></tr>\n");
            }

            html.Append("</table></div>\n");
        }

        return Page("hooks.html", "钩子参考", "钩子", $"SDK 与内置模块声明的全部钩子：名字、种类、值 / 参数 / 结果类型、说明（来自 XML 注释）与 WordPress 的对应。由 <code>netpress docs reference</code> 从代码生成，诊断页「信息 → 钩子目录」与 <code>GET /api/v1/admin/diagnostics/hook-catalog</code> 读的是同一份目录（站点上还会多出已启用插件声明的钩子）。", html.ToString());
    }

    private static string KindLabel(HookKind kind) => kind switch
    {
        HookKind.Action => "事件",
        HookKind.Filter => "过滤",
        HookKind.AsyncFilter => "异步过滤",
        _ => "接管",
    };

    private static string Types(HookDescriptor hook) => hook.Kind switch
    {
        HookKind.Action => "参数 <code>" + Esc(hook.Args) + "</code>",
        HookKind.Takeover => "参数 <code>" + Esc(hook.Args) + "</code> → <code>" + Esc(hook.Result ?? "") + "</code>",
        _ => "值 <code>" + Esc(hook.Value ?? "") + "</code><br>参数 <code>" + Esc(hook.Args) + "</code>",
    };

    // ───────── 注册表 ─────────

    private static string RegistriesPage()
    {
        var html = new StringBuilder();
        var entries = new List<(string Path, PropertyInfo Property)>();
        foreach (var property in typeof(IShellBuilder).GetProperties().OrderBy(static p => p.MetadataToken))
        {
            if (property.PropertyType == typeof(PluginContext))
            {
                continue;
            }

            if (property.PropertyType == typeof(Admin.IAdminBuilder))
            {
                foreach (var nested in property.PropertyType.GetProperties().OrderBy(static p => p.MetadataToken))
                {
                    entries.Add(("shell.Admin." + nested.Name, nested));
                }

                continue;
            }

            entries.Add(("shell." + property.Name, property));
        }

        html.Append("<p>插件在 <code>Configure(IShellBuilder shell)</code> 里经这些注册表登记扩展；Shell 冻结之后注册表只读，运行期在 Shell 容器里注入同一个接口就能查。共 ").Append(entries.Count).Append(" 个。插件自己开放的注册表用 <code>shell.AddRegistry</code> / <code>shell.Registry&lt;T&gt;()</code>，不在这里。</p>\n");
        html.Append("<p>").Append(string.Join(" · ", entries.Select(static e => $"<a href=\"#{Esc(e.Path)}\">{Esc(e.Path)}</a>"))).Append("</p>\n");
        var extensions = ExtensionMethods(typeof(IShellBuilder).Assembly);
        foreach (var (path, property) in entries)
        {
            var type = property.PropertyType;
            html.Append("\n<h2 id=\"").Append(Esc(path)).Append("\"><code>").Append(Esc(path)).Append("</code> · <code>").Append(Esc(TypeNames.Of(type))).Append("</code></h2>\n");
            html.Append("<p>").Append(Inline(XmlDocs.Summary(property))).Append("</p>\n");
            var rows = new List<(string Signature, string Summary)>();
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).OrderBy(static m => m.MetadataToken))
            {
                switch (member)
                {
                    case PropertyInfo p:
                        rows.Add(($"{TypeNames.Of(p)} {p.Name} {{ get; }}", XmlDocs.Summary(p)));
                        break;
                    case MethodInfo m when !m.IsSpecialName:
                        rows.Add((Signature(m, extension: false), XmlDocs.Summary(m)));
                        break;
                }
            }

            foreach (var m in extensions.Where(m => m.GetParameters()[0].ParameterType == type))
            {
                rows.Add((Signature(m, extension: true) + "（扩展方法）", XmlDocs.Summary(m)));
            }

            if (rows.Count == 0)
            {
                continue;
            }

            html.Append("<div class=\"tbl-wrap\"><table>\n  <tr><th>成员</th><th>说明</th></tr>\n");
            foreach (var (signature, summary) in rows)
            {
                html.Append("  <tr><td><code>").Append(Esc(signature)).Append("</code></td><td>").Append(Inline(summary)).Append("</td></tr>\n");
            }

            html.Append("</table></div>\n");
        }

        return Page("registries.html", "注册表参考", "注册表", "插件 <code>Configure</code> 里能用的全部核心注册表：每个注册表的成员与说明（来自 XML 注释）。由 <code>netpress docs reference</code> 从 SDK 生成。", html.ToString());
    }

    private static List<MethodInfo> ExtensionMethods(Assembly assembly) =>
        [.. assembly.GetExportedTypes()
            .Where(static t => t is { IsAbstract: true, IsSealed: true } && t.IsDefined(typeof(ExtensionAttribute), false))
            .SelectMany(static t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(static m => m.IsDefined(typeof(ExtensionAttribute), false))
            .OrderBy(static m => m.DeclaringType!.FullName, StringComparer.Ordinal).ThenBy(static m => m.MetadataToken)];

    private static string Signature(MethodInfo method, bool extension)
    {
        var name = method.Name;
        if (method.IsGenericMethodDefinition)
        {
            name += "<" + string.Join(", ", method.GetGenericArguments().Select(static a => a.Name)) + ">";
        }

        var parameters = method.GetParameters().Skip(extension ? 1 : 0).Select(static p =>
        {
            var text = (p.IsDefined(typeof(ParamArrayAttribute), false) || p.GetCustomAttributesData().Any(static a => a.AttributeType.Name == "ParamCollectionAttribute") ? "params " : "") + TypeNames.Of(p) + " " + p.Name;
            return p.HasDefaultValue ? text + " = " + DefaultText(p.DefaultValue) : text;
        });
        return TypeNames.Returns(method) + " " + name + "(" + string.Join(", ", parameters) + ")";
    }

    private static string DefaultText(object? value) => value switch
    {
        null => "null",
        string s => "\"" + s + "\"",
        bool b => b ? "true" : "false",
        Enum e => e.GetType().Name + "." + e,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    // ───────── Liquid ─────────

    private static string LiquidPage()
    {
        var html = new StringBuilder();
        html.Append("<p>主题模板（Fluid 实现的 Liquid）能用的：顶层变量、核心过滤器与标签、视图类型的成员。Fluid 自带的标准过滤器与标签（<code>date</code>、<code>upcase</code>、<code>if</code>、<code>for</code>、<code>layout</code>、<code>render</code>……）见 Fluid 文档；插件经 <code>shell.Liquid</code> 登记的不在这里。时间一律已换算到站点时区。</p>\n");

        html.Append("\n<h2 id=\"variables\">顶层变量</h2>\n<div class=\"tbl-wrap\"><table>\n  <tr><th>变量</th><th>类型</th><th>说明</th></tr>\n");
        foreach (var variable in LiquidReference.Variables)
        {
            var type = variable.View is { } view ? $"<a href=\"#{Esc(view.Name)}\"><code>{Esc(variable.Type)}</code></a>" : $"<code>{Esc(variable.Type)}</code>";
            html.Append("  <tr><td><code>").Append(Esc(variable.Name)).Append("</code></td><td>").Append(type).Append("</td><td>").Append(Inline(variable.Summary)).Append("</td></tr>\n");
        }

        html.Append("</table></div>\n");
        Entries(html, "filters", "过滤器", LiquidReference.Filters);
        Entries(html, "tags", "标签", LiquidReference.Tags);

        html.Append("\n<h2 id=\"views\">视图类型</h2>\n<p>模板只看得到这些类型（成员名按 snake_case：<code>FeaturedImage</code> 写成 <code>featured_image</code>）；别的对象一律是 nil。</p>\n");
        foreach (var view in LiquidReference.ViewTypes.OrderBy(static t => t.Name, StringComparer.Ordinal))
        {
            html.Append("\n<h3 id=\"").Append(Esc(view.Name)).Append("\"><code>").Append(Esc(view.Name)).Append("</code></h3>\n<p>").Append(Inline(XmlDocs.Summary(view))).Append("</p>\n");
            html.Append("<div class=\"tbl-wrap\"><table>\n  <tr><th>成员</th><th>类型</th><th>说明</th></tr>\n");
            var members = view.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(static p => p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
                .Select(static p => (Name: SnakeCase(p.Name), Type: TypeNames.Of(p), Summary: XmlDocs.Summary(p)))
                .Concat(LiquidReference.ComputedMembers(view).Select(static m => (m.Name, m.Type, m.Summary)))
                .OrderBy(static m => m.Name, StringComparer.Ordinal);
            foreach (var (name, type, summary) in members)
            {
                html.Append("  <tr><td><code>").Append(Esc(name)).Append("</code></td><td><code>").Append(Esc(type)).Append("</code></td><td>").Append(Inline(summary)).Append("</td></tr>\n");
            }

            html.Append("</table></div>\n");
        }

        return Page("liquid.html", "Liquid 参考", "Liquid", "主题模板里的变量、过滤器、标签与视图类型。表格由 <code>netpress docs reference</code> 从主题子系统的参考表与视图类型生成；参考表与实际登记的不一致时测试会挂。", html.ToString());
    }

    private static void Entries(StringBuilder html, string id, string title, IReadOnlyList<LiquidEntry> entries)
    {
        html.Append("\n<h2 id=\"").Append(id).Append("\">").Append(title).Append("</h2>\n<div class=\"tbl-wrap\"><table>\n  <tr><th>名字</th><th>写法</th><th>说明</th><th>WordPress</th></tr>\n");
        foreach (var entry in entries)
        {
            html.Append("  <tr id=\"").Append(id).Append('-').Append(Esc(entry.Name)).Append("\"><td><code>").Append(Esc(entry.Name)).Append("</code></td><td><code>").Append(Esc(entry.Syntax)).Append("</code></td><td>")
                .Append(Inline(entry.Summary)).Append("</td><td>").Append(entry.WordPress is { } wp ? "<code>" + Esc(wp) + "</code>" : "").Append("</td></tr>\n");
        }

        html.Append("</table></div>\n");
    }

    /// <summary>同 Fluid 的 <c>MemberNameStrategies.SnakeCase</c>：大写字母前加下划线（开头除外），全部小写。</summary>
    private static string SnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    // ───────── 区块 ─────────

    private static string BlocksPage()
    {
        var html = new StringBuilder();
        var blocks = CoreBlockCatalog.All;
        html.Append("<p>核心区块 ").Append(blocks.Count).Append(" 个（18「核心区块」），全部服务端渲染。存储格式见 18「区块树」；插件区块用 <code>shell.Blocks.Add</code> 登记，写法见<a href=\"../guide/writing-a-block.html\">怎么写一个区块</a>。编辑器在运行时从 <code>GET /api/v1/blocks</code> 取同一份定义（含插件的）。</p>\n");
        html.Append("<div class=\"tbl-wrap\"><table>\n  <tr><th>区块</th><th>属性</th><th>内容</th><th>supports</th></tr>\n");
        foreach (var block in blocks)
        {
            html.Append("  <tr id=\"").Append(Esc(block.Name)).Append("\"><td><code>").Append(Esc(block.Name)).Append("</code><br>").Append(Esc(NetPress.Localization.I18n.Source[block.Title].Value)).Append('（').Append(Esc(block.Category)).Append('）');
            if (block.Parent.Count > 0)
            {
                html.Append("<br>只在 ").Append(string.Join("、", block.Parent.Select(static p => "<code>" + Esc(p) + "</code>"))).Append(" 里");
            }

            html.Append("</td><td>");
            html.Append(string.Join("<br>", block.Attributes.Select(static a => "<code>" + Esc(a.Name) + "</code> " + Esc(AttributeType(a)) + (a.Default is { } d ? " = <code>" + Esc(d.GetRawText()) + "</code>" : "") + (a.Title is { } t ? "（" + Esc(NetPress.Localization.I18n.Source[t].Value) + "）" : "") + (a.Bindable ? " · 可绑定" : ""))));
            html.Append("</td><td>").Append(Esc(ContentModel(block.Content))).Append("</td><td>").Append(Esc(Supports(block.Supports))).Append("</td></tr>\n");
        }

        html.Append("</table></div>\n");
        return Page("blocks.html", "区块参考", "区块", "核心区块的名字、属性 schema（类型与缺省值）、内容模型与 supports。由 <code>netpress docs reference</code> 从区块子系统的核心定义生成。", html.ToString());
    }

    private static string AttributeType(BlockAttributeDefinition attribute)
    {
        var type = attribute.Type.ToString().ToLowerInvariant();
        if (attribute.Items is { } items)
        {
            type += "<" + items.ToString().ToLowerInvariant() + ">";
        }

        if (attribute.Values.Count > 0)
        {
            type += " [" + string.Join(" | ", attribute.Values) + "]";
        }

        if (attribute.Min is { } min || attribute.Max is not null)
        {
            type += " " + (attribute.Min?.ToString(CultureInfo.InvariantCulture) ?? "") + "–" + (attribute.Max?.ToString(CultureInfo.InvariantCulture) ?? "");
        }

        return type;
    }

    private static string ContentModel(BlockContent content) => content.Kind switch
    {
        BlockContentKind.None => "无",
        _ => content.Kind.ToString().ToLowerInvariant() + (content.Attribute is { } a ? "（" + a + "）" : "") + (content.Allowed.Count > 0 ? "：" + string.Join("、", content.Allowed) : ""),
    };

    private static string Supports(BlockSupports supports)
    {
        var parts = new List<string>();
        if (supports.Align.Count > 0)
        {
            parts.Add("align: " + string.Join(" ", supports.Align));
        }

        if (supports.BackgroundColor)
        {
            parts.Add("背景色");
        }

        if (supports.TextColor)
        {
            parts.Add("文字色");
        }

        foreach (var (enabled, label) in new[]
        {
            (supports.FontSize, "字号"),
            (supports.FontFamily, "字体"),
            (supports.FontWeight, "字重"),
            (supports.FontStyle, "字体样式"),
            (supports.LineHeight, "行高"),
            (supports.LetterSpacing, "字间距"),
            (supports.TextDecoration, "文字装饰"),
            (supports.TextTransform, "字母大小写"),
        })
        {
            if (enabled)
            {
                parts.Add(label);
            }
        }

        if (supports.Padding)
        {
            parts.Add("内边距");
        }

        if (supports.Margin.Count > 0)
        {
            parts.Add("外边距: " + string.Join(" ", supports.Margin));
        }

        if (supports.MinHeight)
        {
            parts.Add("最小高度");
        }

        if (supports.MinWidth)
        {
            parts.Add("最小宽度");
        }

        if (supports.Layout)
        {
            parts.Add("布局");
        }

        if (supports.Layout && supports.BlockGap)
        {
            parts.Add("区块间距");
        }

        if (supports.Anchor)
        {
            parts.Add("锚点");
        }

        if (!supports.ClassName)
        {
            parts.Add("不许自定义类");
        }

        if (!supports.Lock)
        {
            parts.Add("不显示锁定控件");
        }

        if (supports.TemplateLock)
        {
            parts.Add("内部区块锁定");
        }

        return parts.Count == 0 ? "—" : string.Join("；", parts);
    }

    // ───────── 页面骨架 ─────────

    private static string Page(string file, string title, string eyebrow, string lead, string body)
    {
        var html = new StringBuilder();
        html.Append("<!doctype html>\n<html lang=\"zh-CN\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
            .Append("<title>").Append(Esc(title)).Append(" · NetPress</title>\n<link rel=\"stylesheet\" href=\"../assets/style.css\">\n<script src=\"../assets/site.js\" defer></script>\n</head>\n")
            .Append("<body data-page=\"reference/").Append(file).Append("\" data-root=\"../\">\n<main class=\"main\"><article class=\"page\">\n\n")
            .Append("<!-- 这一页由 netpress docs reference 从代码生成，别手改：改代码里的 XML 注释或参考表，再重新生成。 -->\n")
            .Append("<p class=\"eyebrow\">五、参考 · ").Append(Esc(eyebrow)).Append("</p>\n<h1>").Append(Esc(title)).Append("</h1>\n<p class=\"lead\">").Append(lead).Append("</p>\n\n")
            .Append(body)
            .Append("\n</article></main>\n</body>\n</html>\n");
        return html.ToString();
    }

    private static string Esc(string text) => WebUtility.HtmlEncode(text);

    /// <summary>说明文字：先编码，再把反引号包着的写成 <c>&lt;code&gt;</c>。</summary>
    private static string Inline(string text) => Backticked().Replace(Esc(text), static m => "<code>" + m.Groups[1].Value + "</code>");

    [GeneratedRegex("`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex Backticked();
}
