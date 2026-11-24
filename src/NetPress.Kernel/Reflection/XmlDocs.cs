using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NetPress.Kernel.Reflection;

/// <summary>
/// 读程序集旁边的 XML 文档注释（<c>{程序集名}.xml</c>，构建时生成），给钩子目录与开发者参考用。
/// 说明文字整理成一行纯文本：<c>&lt;c&gt;</c>、<c>&lt;see cref&gt;</c>、<c>&lt;paramref&gt;</c> 都写成反引号包起来的代码（<c>`x`</c>），其余标签去掉、空白合并。
/// 找不到 XML 文件或成员时给空串，不抛。
/// </summary>
public static partial class XmlDocs
{
    private static readonly ConditionalWeakTable<Assembly, IReadOnlyDictionary<string, XElement>> Files = new();

    /// <summary>类型的 <c>summary</c>。</summary>
    /// <param name="type">类型。</param>
    /// <returns>一行说明；没有为空串。</returns>
    public static string Summary(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Text(Member(type.Assembly, "T:" + TypeId(type)), "summary");
    }

    /// <summary>字段、属性、方法的 <c>summary</c>。</summary>
    /// <param name="member">成员。</param>
    /// <returns>一行说明；没有为空串。</returns>
    public static string Summary(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return Text(Element(member), "summary");
    }

    /// <summary>方法某个参数的说明。</summary>
    /// <param name="method">方法。</param>
    /// <param name="parameter">参数名。</param>
    /// <returns>一行说明；没有为空串。</returns>
    public static string Parameter(MethodBase method, string parameter)
    {
        ArgumentNullException.ThrowIfNull(method);
        var element = Element(method);
        var node = element?.Elements("param").FirstOrDefault(p => (string?)p.Attribute("name") == parameter);
        return node is null ? "" : Normalize(node);
    }

    /// <summary>成员的 <c>returns</c>。</summary>
    /// <param name="method">方法。</param>
    /// <returns>一行说明；没有为空串。</returns>
    public static string Returns(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return Text(Element(method), "returns");
    }

    /// <summary>成员的文档 ID（<c>F:Ns.Type.Field</c>、<c>M:Ns.Type.Method(System.String)</c>……，同 C# 编译器的写法）。</summary>
    /// <param name="member">成员。</param>
    /// <returns>ID。</returns>
    public static string Id(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member switch
        {
            Type type => "T:" + TypeId(type),
            FieldInfo field => "F:" + TypeId(field.DeclaringType!) + "." + field.Name,
            PropertyInfo property => "P:" + TypeId(property.DeclaringType!) + "." + property.Name + Parameters(property.GetIndexParameters(), null),
            EventInfo e => "E:" + TypeId(e.DeclaringType!) + "." + e.Name,
            MethodBase method => "M:" + TypeId(method.DeclaringType!) + "." + MethodName(method) + Parameters(method.GetParameters(), method),
            _ => "",
        };
    }

    private static XElement? Element(MemberInfo member) => member is Type type ? Member(type.Assembly, "T:" + TypeId(type)) : Member(member.Module.Assembly, Id(member));

    private static string MethodName(MethodBase method)
    {
        var name = method.IsConstructor ? "#ctor" : method.Name;
        return method.IsGenericMethodDefinition || method.IsGenericMethod ? name + "``" + method.GetGenericArguments().Length : name;
    }

    private static string Parameters(ParameterInfo[] parameters, MethodBase? method) =>
        parameters.Length == 0 ? "" : "(" + string.Join(',', parameters.Select(p => ParameterTypeId(p.ParameterType, method))) + ")";

    /// <summary>类型在文档 ID 里的写法：嵌套类用点，泛型定义带反引号与参数个数。</summary>
    private static string TypeId(Type type)
    {
        if (type.IsNested)
        {
            return TypeId(type.DeclaringType!) + "." + type.Name;
        }

        return (type.Namespace is { Length: > 0 } ns ? ns + "." : "") + type.Name;
    }

    /// <summary>参数类型的写法：泛型实参用花括号，方法泛型参数 <c>``0</c>，类型泛型参数 <c>`0</c>，引用加 <c>@</c>，数组加 <c>[]</c>。</summary>
    private static string ParameterTypeId(Type type, MethodBase? method)
    {
        if (type.IsByRef)
        {
            return ParameterTypeId(type.GetElementType()!, method) + "@";
        }

        if (type.IsArray)
        {
            return ParameterTypeId(type.GetElementType()!, method) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        }

        if (type.IsGenericParameter)
        {
            return type.DeclaringMethod is not null ? "``" + type.GenericParameterPosition : "`" + type.GenericParameterPosition;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var name = TypeId(definition);
            var tick = name.LastIndexOf('`');
            if (tick > 0)
            {
                name = name[..tick];
            }

            return name + "{" + string.Join(',', type.GetGenericArguments().Select(a => ParameterTypeId(a, method))) + "}";
        }

        return TypeId(type);
    }

    /// <summary>直接取得成员的 XML 文档节点（找不到返回 <see langword="null"/>）。</summary>
    public static XElement? MemberElement(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return Element(member);
    }

    private static XElement? Member(Assembly assembly, string id)
    {
        var members = Files.GetValue(assembly, static asm =>
        {
            if (string.IsNullOrEmpty(asm.Location))
            {
                return new Dictionary<string, XElement>(StringComparer.Ordinal);
            }

            var path = Path.ChangeExtension(asm.Location, ".xml");
            if (!File.Exists(path))
            {
                return new Dictionary<string, XElement>(StringComparer.Ordinal);
            }

            try
            {
                var document = XDocument.Load(path);
                var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
                foreach (var member in document.Descendants("member"))
                {
                    if ((string?)member.Attribute("name") is { } name)
                    {
                        result[name] = member;
                    }
                }

                return result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                return new Dictionary<string, XElement>(StringComparer.Ordinal);
            }
        });
        return members.GetValueOrDefault(id);
    }

    private static string Text(XElement? member, string tag) => member?.Element(tag) is { } element ? Normalize(element) : "";

    /// <summary>把注释节点整理成一行：代码类的标签换成反引号，其余只留文字。</summary>
    private static string Normalize(XElement element)
    {
        var text = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            Append(text, node);
        }

        return Whitespace().Replace(text.ToString(), " ").Trim();
    }

    private static void Append(StringBuilder text, XNode node)
    {
        switch (node)
        {
            case XText t:
                text.Append(t.Value);
                break;
            case XElement { Name.LocalName: "c" or "code" } c:
                text.Append('`').Append(Whitespace().Replace(c.Value, " ").Trim()).Append('`');
                break;
            case XElement { Name.LocalName: "see" or "seealso" } see:
                if (see.Nodes().Any())
                {
                    foreach (var child in see.Nodes())
                    {
                        Append(text, child);
                    }
                }
                else if ((string?)see.Attribute("langword") is { } word)
                {
                    text.Append('`').Append(word).Append('`');
                }
                else if ((string?)see.Attribute("cref") is { } cref)
                {
                    text.Append('`').Append(ShortCref(cref)).Append('`');
                }
                else if ((string?)see.Attribute("href") is { } href)
                {
                    text.Append(href);
                }

                break;
            case XElement { Name.LocalName: "paramref" or "typeparamref" } reference:
                text.Append('`').Append((string?)reference.Attribute("name")).Append('`');
                break;
            case XElement { Name.LocalName: "para" or "br" } block:
                text.Append(' ');
                foreach (var child in block.Nodes())
                {
                    Append(text, child);
                }

                text.Append(' ');
                break;
            case XElement other:
                foreach (var child in other.Nodes())
                {
                    Append(text, child);
                }

                break;
        }
    }

    /// <summary><c>T:NetPress.Contents.ContentHooks</c> → <c>ContentHooks</c>；<c>M:Ns.Type.Method(System.String)</c> → <c>Type.Method</c>；泛型的反引号去掉。</summary>
    private static string ShortCref(string cref)
    {
        var body = cref.Length > 2 && cref[1] == ':' ? cref[2..] : cref;
        var paren = body.IndexOf('(', StringComparison.Ordinal);
        if (paren >= 0)
        {
            body = body[..paren];
        }

        body = GenericArity().Replace(body, "");
        var parts = body.Split('.');
        var memberLike = cref.StartsWith("M:", StringComparison.Ordinal) || cref.StartsWith("P:", StringComparison.Ordinal) || cref.StartsWith("F:", StringComparison.Ordinal) || cref.StartsWith("E:", StringComparison.Ordinal);
        return memberLike && parts.Length >= 2 ? parts[^2] + "." + parts[^1] : parts[^1];
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"``?\d+", RegexOptions.CultureInvariant)]
    private static partial Regex GenericArity();
}
