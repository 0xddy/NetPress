using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetPress.Blocks;

/// <summary>投影区块正文内的 MathML，保留 LaTeX 源码供下次编辑。</summary>
public static class InlineMath
{
    private const string MathNamespace = "http://www.w3.org/1998/Math/MathML";
    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "semantics", "annotation", "mi", "mn", "mo", "mtext", "ms", "mspace", "mrow", "mfrac", "msqrt", "mroot",
        "mstyle", "merror", "mpadded", "mphantom", "mfenced", "menclose", "msub", "msup", "msubsup", "munder",
        "mover", "munderover", "mmultiscripts", "mprescripts", "none", "mtable", "mtr", "mlabeledtr", "mtd",
    };
    private static readonly HashSet<string> Presentation = new(StringComparer.Ordinal)
    {
        "accent", "accentunder", "align", "bevelled", "close", "columnalign", "columnlines", "columnspacing", "columnspan",
        "columnwidth", "depth", "displaystyle", "fence", "form", "frame", "framespacing", "height", "largeop",
        "linethickness", "lspace", "mathbackground", "mathcolor", "mathsize", "mathvariant", "maxsize", "minsize",
        "movablelimits", "notation", "open", "rowalign", "rowlines", "rowspacing", "rowspan", "rspace", "scriptlevel",
        "separator", "separators", "stretchy", "symmetric", "voffset", "width",
    };

    /// <summary>仅接受带源码的行内公式。删除未知元素、外部资源与交互属性，并限制公式大小和深度。</summary>
    public static string? Markup(string? markup) => Normalize(markup, blockStyles: false);

    internal static string? BlockMarkup(string? markup) => Normalize(markup, blockStyles: true);

    private static string? Normalize(string? markup, bool blockStyles)
    {
        if (markup is not { Length: > 0 and <= 65536 })
            return null;
        XElement root;
        try
        {
            using var input = new StringReader(markup.Replace("&nbsp;", "&#160;", StringComparison.Ordinal));
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 });
            root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root!;
        }
        catch (XmlException)
        {
            return null;
        }
        if (root.Name.LocalName != "math" || !MathName(root.Name) || (string?)root.Attribute("data-latex") is not { Length: <= 4096 } latex)
            return null;
        var result = new StringBuilder();
        using var writer = XmlWriter.Create(result, new XmlWriterSettings { OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.None });
        writer.WriteStartElement("math");
        writer.WriteAttributeString("data-latex", latex);
        var count = 0;
        if (!WriteChildren(root, writer, 0, ref count, blockStyles))
            return null;
        writer.WriteFullEndElement();
        writer.Flush();
        return result.ToString();
    }

    private static bool WriteChildren(XElement parent, XmlWriter writer, int depth, ref int count, bool blockStyles)
    {
        if (depth > 32)
            return false;
        foreach (var node in parent.Nodes())
        {
            if (++count > 1024)
                return false;
            if (node is XText text)
            {
                writer.WriteString(text.Value);
                continue;
            }
            if (node is not XElement element || !MathName(element.Name) || !Elements.Contains(element.Name.LocalName))
                continue;
            var name = element.Name.LocalName;
            if (name == "annotation" && (string?)element.Attribute("encoding") != "application/x-tex")
                continue;
            writer.WriteStartElement(name);
            if (name == "annotation")
            {
                writer.WriteAttributeString("encoding", "application/x-tex");
                writer.WriteString(string.Concat(element.Nodes().OfType<XText>().Select(part => part.Value)));
            }
            else
            {
                foreach (var attribute in element.Attributes())
                {
                    if (blockStyles && attribute.Name == "style" && BlockCss.Declarations(attribute.Value) is { } style)
                    {
                        writer.WriteAttributeString("style", style);
                        continue;
                    }
                    if (attribute.Name.NamespaceName.Length == 0 && Presentation.Contains(attribute.Name.LocalName) && attribute.Value.Length <= 128 &&
                        attribute.Value.All(c => char.IsAsciiLetterOrDigit(c) || " -+.#,%/".Contains(c, StringComparison.Ordinal)))
                    {
                        writer.WriteAttributeString(attribute.Name.LocalName, attribute.Value);
                    }
                }
                if (!WriteChildren(element, writer, depth + 1, ref count, blockStyles))
                    return false;
            }
            writer.WriteFullEndElement();
        }
        return true;
    }

    private static bool MathName(XName name) => name.NamespaceName is "" or MathNamespace;
}
