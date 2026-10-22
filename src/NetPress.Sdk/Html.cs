using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace NetPress;

/// <summary>
/// 一段可信的 HTML：由核心或插件生成、已经转义或清洗过，模板输出时不再编码。
/// 普通字符串在 <c>{{ }}</c> 里一律 HTML 编码；只有这个类型原样输出。
/// </summary>
/// <param name="Value">HTML 文本。</param>
public readonly record struct Html(string Value)
{
    /// <summary>空 HTML。</summary>
    public static Html Empty { get; } = new("");

    /// <summary>是否为空。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    /// <summary>HTML 转义（<c>&lt; &gt; &amp; " '</c>；非 ASCII 字符原样保留，中文不会变成实体）。插件生成标签、属性值时用。</summary>
    /// <param name="text">文本；空为 <c>""</c>。</param>
    /// <returns>转义后的文本。</returns>
    public static string Escape(string? text) => text is null ? "" : TextEncoder.Encode(text);

    /// <summary>把普通文本转义成一段 <see cref="Html"/>。</summary>
    /// <param name="text">文本。</param>
    /// <returns>HTML。</returns>
    public static Html From(string? text) => new(Escape(text));

    private static readonly HtmlEncoder TextEncoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <inheritdoc />
    public override string ToString() => Value ?? "";
}
