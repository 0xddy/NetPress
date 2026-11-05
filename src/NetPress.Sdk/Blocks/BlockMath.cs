using System.Security;
using System.Xml.Linq;

namespace NetPress.Blocks;

/// <summary>独立数学区块的安全 MathML 投影，与行内公式共用元素、属性和资源限制。</summary>
public static class BlockMath
{
    /// <summary>生成块级公式；空源码或超限、无法安全解析的表达式不输出。</summary>
    /// <param name="latex">作者保留的 LaTeX 源码。</param>
    /// <param name="mathML">不包含外层 math 标签的 MathML。</param>
    /// <returns>经过白名单清洗的块级 math 标签；无有效公式时为空。</returns>
    public static string? Markup(string? latex, string? mathML)
    {
        if (string.IsNullOrEmpty(latex) || latex.Length > 4096 || mathML is { Length: > 65536 })
            return null;
        var markup = InlineMath.BlockMarkup("<math data-latex=\"" + SecurityElement.Escape(latex) + "\">" + mathML + "</math>");
        if (markup is null)
            return null;
        var root = XElement.Parse(markup, LoadOptions.PreserveWhitespace);
        root.Attribute("data-latex")!.Remove();
        root.SetAttributeValue("display", "block");
        return root.ToString(SaveOptions.DisableFormatting);
    }
}
