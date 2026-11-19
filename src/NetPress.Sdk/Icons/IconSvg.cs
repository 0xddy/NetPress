using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NetPress.Blocks;

namespace NetPress.Icons;

/// <summary>图标 SVG 的受限投影；只允许原生图标库的 svg、path、polygon，不加载任何外部资源。</summary>
public static partial class IconSvg
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    /// <summary>清洗 SVG；禁止 DTD、外部命名空间、事件、链接、脚本和资源引用，并限制大小与节点数。</summary>
    /// <param name="svg">单个 SVG 根元素。</param>
    /// <returns>安全 SVG；无法解析或超限时为空。</returns>
    public static string? Markup(string? svg)
    {
        if (svg is not { Length: > 0 and <= 65536 })
            return null;
        XElement root;
        try
        {
            using var input = new StringReader(svg);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 });
            root = XDocument.Load(reader).Root!;
        }
        catch (XmlException)
        {
            return null;
        }
        if (root.Name.LocalName != "svg" || !AllowedNamespace(root))
            return null;
        var sourceCount = 0;
        foreach (var element in root.DescendantsAndSelf())
        {
            if (++sourceCount > 1024 || element.Ancestors().Take(33).Count() > 32)
                return null;
        }
        var count = 0;
        var output = Project(root, 0, ref count);
        return output?.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement? Project(XElement element, int depth, ref int count)
    {
        if (depth > 32 || ++count > 1024 || !AllowedNamespace(element))
            return null;
        var name = element.Name.LocalName;
        var output = new XElement(XName.Get(name, SvgNamespace));
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name.NamespaceName.Length > 0 || attribute.Value.Length > 65536)
                continue;
            var key = attribute.Name.LocalName;
            var value = attribute.Value;
            var allowed = name switch
            {
                "svg" => key switch
                {
                    "viewBox" => ViewBox(value),
                    "width" or "height" => value.Length <= 128 && BlockCss.Length(value) is not null,
                    "class" => value.Length <= 512 && ClassNames().IsMatch(value),
                    "aria-hidden" or "focusable" => value is "true" or "false",
                    "role" => value is "img" or "presentation" or "none",
                    _ => false,
                },
                "path" or "polygon" => key switch
                {
                    "fill" => value.Length <= 128 && !value.Contains(';', StringComparison.Ordinal) && BlockCss.Declarations("color:" + value) is not null,
                    "fill-rule" => value is "evenodd" or "nonzero",
                    "d" when name == "path" => PathData().IsMatch(value),
                    "points" when name == "polygon" => Numbers().IsMatch(value),
                    "transform" => value.Length <= 1024 && Transform().IsMatch(value),
                    "focusable" when name == "polygon" => value is "true" or "false",
                    _ => false,
                },
                _ => false,
            };
            if (allowed)
                output.SetAttributeValue(key, value);
        }
        foreach (var child in element.Elements())
        {
            if (!AllowedNamespace(child))
                continue;
            if (child.Name.LocalName is "svg" or "path" or "polygon")
            {
                var projected = Project(child, depth + 1, ref count);
                if (projected is null)
                    return null;
                output.Add(projected);
            }
            else if (child.Name.LocalName == "g")
            {
                // 原生白名单移除组标签，但保留其中的安全路径；组上的变换不会继承。
                var group = Project(child, depth + 1, ref count);
                if (group is null)
                    return null;
                output.Add(group.Elements());
            }
        }
        return output;
    }

    private static bool AllowedNamespace(XElement element) => element.Name.NamespaceName is "" or SvgNamespace;

    private static bool ViewBox(string value)
    {
        if (value.Length > 128)
            return false;
        var parts = value.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4)
            return false;
        for (var index = 0; index < parts.Length; index++)
        {
            if (!double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || index >= 2 && number <= 0)
                return false;
        }
        return true;
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9_ -]*\z")]
    private static partial Regex ClassNames();

    [GeneratedRegex(@"\A[MmZzLlHhVvCcSsQqTtAaEe0-9+.,\s-]*\z")]
    private static partial Regex PathData();

    [GeneratedRegex(@"\A[0-9eE+.,\s-]*\z")]
    private static partial Regex Numbers();

    [GeneratedRegex(@"\A(?:(?:matrix|translate|scale|rotate|skewX|skewY)\([0-9eE+.,\s-]+\)\s*)+\z")]
    private static partial Regex Transform();
}
