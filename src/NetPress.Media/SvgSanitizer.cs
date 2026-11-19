using System.Text;
using System.Xml;

namespace NetPress.Media;

/// <summary>将上传或旧媒体中的 SVG 写成静态矢量图。只保留绘图标记、安全样式和本文件片段引用。</summary>
internal static class SvgSanitizer
{
    private const string Svg = "http://www.w3.org/2000/svg";
    private const string Xlink = "http://www.w3.org/1999/xlink";
    private static readonly HashSet<string> Elements = Names("svg g defs symbol use title desc path rect circle ellipse line polyline polygon text tspan textPath linearGradient radialGradient stop clipPath mask pattern marker image a filter feBlend feColorMatrix feComponentTransfer feFuncR feFuncG feFuncB feFuncA feComposite feFlood feGaussianBlur feMerge feMergeNode feOffset");
    private static readonly HashSet<string> Attributes = Names("id class version viewBox preserveAspectRatio x y x1 y1 x2 y2 cx cy r rx ry fx fy fr width height d points dx dy textLength lengthAdjust rotate pathLength gradientUnits gradientTransform spreadMethod offset clipPathUnits maskUnits maskContentUnits patternUnits patternContentUnits patternTransform markerUnits markerWidth markerHeight refX refY orient filterUnits primitiveUnits in in2 result stdDeviation mode operator type values tableValues slope intercept amplitude exponent scale k1 k2 k3 k4 startOffset method spacing role aria-label aria-labelledby aria-describedby");
    private static readonly HashSet<string> Properties = Names("fill fill-rule fill-opacity stroke stroke-width stroke-opacity stroke-linecap stroke-linejoin stroke-dasharray stroke-dashoffset stroke-miterlimit color opacity stop-color stop-opacity flood-color flood-opacity clip-path clip-rule mask filter marker-start marker-mid marker-end transform vector-effect display visibility overflow font-family font-size font-weight font-style text-anchor dominant-baseline alignment-baseline baseline-shift letter-spacing word-spacing paint-order shape-rendering color-interpolation color-interpolation-filters");
    private static readonly HashSet<string> Functions = Names("rgb rgba hsl hsla matrix translate translateX translateY scale scaleX scaleY rotate skewX skewY");
    private static readonly HashSet<string> ReferenceProperties = Names("fill stroke clip-path mask filter marker-start marker-mid marker-end");

    private static HashSet<string> Names(string names) => new(names.Split(' '), StringComparer.Ordinal);

    public static byte[]? Clean(Stream input, long limit)
    {
        using var output = new MemoryStream();
        try
        {
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersInDocument = limit,
            });
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "svg" || reader.NamespaceURI is not (Svg or ""))
                return null;
            var sourceNamespace = reader.NamespaceURI;
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { OmitXmlDeclaration = true, Encoding = new UTF8Encoding(false) }))
            {
                while (!reader.EOF)
                {
                    if (reader.Depth > 128 || output.Length > limit)
                        return null;
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        var element = reader.LocalName;
                        if (reader.NamespaceURI == sourceNamespace && element == "style")
                        {
                            var css = StyleSheet(reader.ReadElementContentAsString());
                            if (css.Length > 0)
                                writer.WriteElementString("style", Svg, css);
                            continue;
                        }
                        if (reader.NamespaceURI != sourceNamespace || !Elements.Contains(element))
                        {
                            reader.Skip();
                            continue;
                        }
                        writer.WriteStartElement(element, Svg);
                        WriteAttributes(reader, writer, element);
                        if (reader.IsEmptyElement)
                            writer.WriteEndElement();
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement)
                    {
                        writer.WriteEndElement();
                    }
                    else if (reader.Depth > 0 && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                    {
                        writer.WriteString(reader.Value);
                    }

                    reader.Read();
                }
            }
            return output.Length <= limit ? output.ToArray() : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static void WriteAttributes(XmlReader reader, XmlWriter writer, string element)
    {
        string? href = null;
        while (reader.MoveToNextAttribute())
        {
            var name = reader.LocalName;
            var value = reader.Value.Trim();
            if (name == "href" && reader.NamespaceURI is "" or Xlink)
            {
                if (Fragment(value) || (element == "image" && RasterData(value)))
                    href = value;
            }
            else if (reader.NamespaceURI == "http://www.w3.org/XML/1998/namespace" && name is "space" or "lang")
            {
                writer.WriteAttributeString("xml", name, reader.NamespaceURI, value);
            }
            else if (reader.NamespaceURI.Length == 0)
            {
                if (name == "style")
                {
                    writer.WriteAttributeString("style", Declarations(value));
                }
                else if (Attributes.Contains(name) || Properties.Contains(name))
                {
                    if (name is "aria-label" or "aria-labelledby" or "aria-describedby" || SafeValue(name, value))
                        writer.WriteAttributeString(name, value);
                }
            }
        }
        reader.MoveToElement();
        if (href is not null)
            writer.WriteAttributeString("href", href);
    }

    private static bool Fragment(string value) => value.Length > 1 && value[0] == '#'
        && value.Skip(1).All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');

    private static bool RasterData(string value)
    {
        var split = value.IndexOf(',');
        if (split < 0 || value[..split] is not ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/gif;base64" or "data:image/webp;base64"))
            return false;
        try
        {
            var bytes = Convert.FromBase64String(value[(split + 1)..]);
            return MediaSniffer.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, MediaSniffer.HeaderLength))) is { } detected
                && value.StartsWith("data:" + detected.Mime + ";", StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool SafeValue(string name, string value)
    {
        if (ReferenceProperties.Contains(name) && value.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
            return Fragment(value[4..^1].Trim().Trim('"', '\''));
        var start = 0;
        while (start < value.Length)
        {
            var c = value[start++];
            if (c == '(')
            {
                var word = start - 1;
                while (word > 0 && char.IsAsciiLetter(value[word - 1]))
                    word--;
                if (!Functions.Contains(value[word..(start - 1)]))
                    return false;
                var end = value.IndexOf(')', start);
                if (end < 0 || !value[start..end].All(static t => char.IsAsciiLetterOrDigit(t) || char.IsWhiteSpace(t) || t is '.' or '+' or '-' or ',' or '%' or '/'))
                    return false;
                start = end + 1;
            }
            else if (!char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c) && c is not ('+' or '-' or '.' or ',' or '%' or '_' or '#'))
            {
                return false;
            }
        }
        return true;
    }

    private static string Declarations(string text)
    {
        var result = new StringBuilder();
        foreach (var declaration in text.Split(';'))
        {
            var colon = declaration.IndexOf(':');
            if (colon <= 0)
                continue;
            var property = declaration[..colon].Trim();
            var value = declaration[(colon + 1)..].Trim();
            if (Properties.Contains(property) && SafeValue(property, value))
                result.Append(property).Append(':').Append(value).Append(';');
        }
        return result.ToString();
    }

    private static string StyleSheet(string text)
    {
        var result = new StringBuilder();
        foreach (var rule in text.Split('}'))
        {
            var brace = rule.IndexOf('{');
            if (brace <= 0)
                continue;
            var selector = rule[..brace].Trim();
            if (!selector.All(static c => char.IsAsciiLetterOrDigit(c) || char.IsWhiteSpace(c) || c is '.' or '#' or '-' or '_' or ',' or '>' or '*'))
                continue;
            var declarations = Declarations(rule[(brace + 1)..]);
            if (declarations.Length > 0)
                result.Append(selector).Append('{').Append(declarations).Append('}');
        }
        return result.ToString();
    }
}
