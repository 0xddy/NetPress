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

    /// <summary>说明符 → 地址（带版本串）。顺序固定，输出的 JSON 也固定。</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Entries { get; } =
    [
        Vendor("react", "react"),
        Vendor("react-dom", "react-dom"),
        Vendor("react-dom/client", "react-dom-client"),
        Vendor("react/jsx-runtime", "jsx-runtime"),
        Vendor("preact", "preact"),
        Vendor("preact/hooks", "preact-hooks"),
        Vendor("prosemirror-model", "prosemirror-model"),
        Vendor("prosemirror-state", "prosemirror-state"),
        Vendor("prosemirror-view", "prosemirror-view"),
        Vendor("prosemirror-transform", "prosemirror-transform"),
        Vendor("prosemirror-history", "prosemirror-history"),
        Vendor("prosemirror-keymap", "prosemirror-keymap"),
        Vendor("prosemirror-commands", "prosemirror-commands"),
        Vendor("prosemirror-inputrules", "prosemirror-inputrules"),
        Vendor("prosemirror-dropcursor", "prosemirror-dropcursor"),
        Vendor("prosemirror-gapcursor", "prosemirror-gapcursor"),
        new("@netpress/editor-sdk", EditorBase + "editor-sdk.js?v=" + Version),
        new("@netpress/editor", EditorBase + "editor.js?v=" + Version),
    ];

    /// <summary><c>&lt;script type="importmap"&gt;</c> 的内容：<c>{"imports":{…}}</c>，顺序与 <see cref="Entries"/> 一致。</summary>
    public static string Json { get; } = Write();

    private static KeyValuePair<string, string> Vendor(string specifier, string file) => new(specifier, VendorBase + file + ".js?v=" + Version);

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
