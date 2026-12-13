using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using NetPress.Kernel;

namespace NetPress.Admin;

/// <summary>
/// 后台的 import map：编辑器与插件的 JS 应用页、区块编辑模块共享的依赖，由后台提供一份，模块里只写说明符（<c>import … from "react"</c>）。
/// 文件由 <c>client/editor</c> 的 vendor 构建产出到 <c>NetPress.Admin/wwwroot/editor/vendor/</c>；<c>react</c> 是 <c>preact/compat</c>。
/// </summary>
public static class AdminImportMap
{
    private static readonly string Version = Uri.EscapeDataString(NetPressVersion.Current.ToNormalizedString());

    /// <summary>编辑器产物的目录。</summary>
    public const string EditorBase = "/_content/NetPress.Admin/editor/";

    /// <summary>共享依赖的目录。</summary>
    public const string VendorBase = EditorBase + "vendor/";

    /// <summary>编辑器模块的说明符：内容编辑页的挂载点用它做 <c>data-np-module</c>，经 import map 解析。</summary>
    public const string EditorSpecifier = "@netpress/editor";

    /// <summary>站点全局样式中的独立纯色取色器。</summary>
    public const string StyleColorPickerSpecifier = "@netpress/editor/style-color-picker";

    /// <summary>修订对比页的模块（import map 里的说明符）。</summary>
    public const string RevisionsSpecifier = "@netpress/editor/revisions";

    /// <summary>经典编辑器（缺省的编辑方式，照 WordPress）的模块。</summary>
    public const string ClassicSpecifier = "@netpress/editor/classic";

    /// <summary>画布样式表（当前主题的令牌与全局样式，改写到 .npe-canvas 之下）；与 NetPress.Theming 的 EditorStylesPipeline.RoutePath 一致。</summary>
    public const string CanvasStyle = "/_np/editor/styles.css";

    /// <summary>编辑器样式表（内容编辑页的挂载点用它做 <c>data-np-style</c>）。</summary>
    public static string EditorStyle { get; } = EditorBase + "editor.css?v=" + Version;

    /// <summary>纯色取色器的样式表。</summary>
    public static string StyleColorPickerStyle { get; } = EditorBase + "style-color-picker.css?v=" + Version;

    /// <summary>修订对比页的样式表。</summary>
    public static string RevisionsStyle { get; } = EditorBase + "revisions.css?v=" + Version;

    /// <summary>经典编辑器的样式表。</summary>
    public static string ClassicStyle { get; } = EditorBase + "classic.css?v=" + Version;

    // 静态初始化按文本顺序：共享文件表要排在 Entries 前面
    private static readonly (string Specifier, string File)[] Shared =
    [
        ("react", "react"),
        ("react-dom", "react-dom"),
        ("react-dom/client", "react-dom-client"),
        ("react/jsx-runtime", "jsx-runtime"),
        ("preact/jsx-runtime", "jsx-runtime"),
        ("preact", "preact"),
        ("preact/hooks", "preact-hooks"),
        ("prosemirror-model", "prosemirror-model"),
        ("prosemirror-state", "prosemirror-state"),
        ("prosemirror-view", "prosemirror-view"),
        ("prosemirror-transform", "prosemirror-transform"),
        ("prosemirror-history", "prosemirror-history"),
        ("prosemirror-keymap", "prosemirror-keymap"),
        ("prosemirror-commands", "prosemirror-commands"),
        ("prosemirror-inputrules", "prosemirror-inputrules"),
        ("prosemirror-dropcursor", "prosemirror-dropcursor"),
        ("prosemirror-gapcursor", "prosemirror-gapcursor"),
    ];

    /// <summary>
    /// 说明符 → 地址（带版本串）。顺序固定，输出的 JSON 也固定。
    /// 每个共享文件另有一条「不带版本串的绝对地址 → 带版本串的地址」：vendor 文件之间按相对路径互相引用（<c>./prosemirror-state.js</c>），
    /// 浏览器把带不带 <c>?v=</c> 当两个模块，没有这条别名 ProseMirror 会被装两份（两份 Plugin 的键会撞）。
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Entries { get; } = Build();

    private static List<KeyValuePair<string, string>> Build()
    {
        var entries = new List<KeyValuePair<string, string>>();
        foreach (var (specifier, file) in Shared)
        {
            entries.Add(new(specifier, VendorBase + file + ".js?v=" + Version));
        }

        entries.Add(new("@netpress/editor-sdk", EditorBase + "editor-sdk.js?v=" + Version));
        entries.Add(new("@netpress/editor-sdk/errors", EditorBase + "editor-sdk.js?v=" + Version));
        entries.Add(new(EditorSpecifier, EditorBase + "editor.js?v=" + Version));
        entries.Add(new(StyleColorPickerSpecifier, EditorBase + "style-color-picker.js?v=" + Version));
        entries.Add(new(RevisionsSpecifier, EditorBase + "revisions.js?v=" + Version));
        entries.Add(new(ClassicSpecifier, EditorBase + "classic.js?v=" + Version));

        // 别名：不带版本串的绝对地址也指到带版本串的那一份
        foreach (var (_, file) in Shared.DistinctBy(static s => s.File))
        {
            entries.Add(new(VendorBase + file + ".js", VendorBase + file + ".js?v=" + Version));
        }

        entries.Add(new(EditorBase + "editor-sdk.js", EditorBase + "editor-sdk.js?v=" + Version));
        entries.Add(new(EditorBase + "classic.js", EditorBase + "classic.js?v=" + Version));
        return entries;
    }



    /// <summary><c>&lt;script type="importmap"&gt;</c> 的内容：<c>{"imports":{…}}</c>，顺序与 <see cref="Entries"/> 一致。</summary>
    public static string Json { get; } = Write();


    /// <summary>写成一行 JSON：放行全部 Unicode，HTML 敏感字符照旧转义（<c>&lt;</c> 出来是 <c>U+003C</c> 的转义写法，嵌在页面里安全）。</summary>
    private static string Write()
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("imports");
            foreach (var (specifier, url) in Entries)
            {
                writer.WriteString(specifier, url);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
