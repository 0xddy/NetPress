using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Components;

namespace NetPress.Admin.Components.Pages.UiSpec;

/// <summary>
/// 规范页的参数表：用反射列出组件真实的 <see cref="ParameterAttribute"/> 属性（名字、类型、缺省值、是否必填），
/// 说明取组件源码里的 XML 注释（构建时生成的 <c>NetPress.UI.xml</c>，和程序集放在一起；找不到就只列名字）。
/// 组件改了参数，这张表跟着变，不用手抄。
/// </summary>
internal static partial class UiParamDocs
{
    private static readonly ConcurrentDictionary<Assembly, IReadOnlyDictionary<string, IReadOnlyList<UiDocRun>>> Docs = new();

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<UiParam>> Cache = new();

    /// <summary>某个组件的参数，按源码里的声明顺序；透传其余属性的那一个放最后。</summary>
    /// <param name="component">组件类型。</param>
    /// <returns>参数表。</returns>
    public static IReadOnlyList<UiParam> For(Type component) => Cache.GetOrAdd(component, Build);

    private static IReadOnlyList<UiParam> Build(Type component)
    {
        var docs = Docs.GetOrAdd(component.Assembly, LoadDocs);
        var sample = TryCreate(component);
        var nullability = new NullabilityInfoContext();
        return
        [
            .. component.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => (Property: p, Attribute: p.GetCustomAttribute<ParameterAttribute>()))
                .Where(static x => x.Attribute is not null)
                .OrderBy(static x => x.Attribute!.CaptureUnmatchedValues ? 1 : 0)
                .ThenBy(static x => x.Property.MetadataToken)
                .Select(x => new UiParam(
                    x.Property.Name,
                    TypeName(x.Property.PropertyType, nullability.Create(x.Property)),
                    EnumValues(x.Property.PropertyType),
                    x.Attribute!.CaptureUnmatchedValues ? null : DefaultText(sample, x.Property),
                    x.Property.GetCustomAttribute<EditorRequiredAttribute>() is not null,
                    docs.TryGetValue("P:" + MemberTypeName(x.Property.DeclaringType!) + "." + x.Property.Name, out var summary) ? summary : [])),
        ];
    }

    private static object? TryCreate(Type component)
    {
        try
        {
            return Activator.CreateInstance(component);
        }
        catch (Exception ex) when (ex is MissingMethodException or TargetInvocationException or MemberAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>缺省值的写法：布尔、数字、枚举、非空字符串照写；空串、空集合、委托、插槽一律不写。</summary>
    private static string? DefaultText(object? sample, PropertyInfo property)
    {
        if (sample is null || property.GetMethod is null)
        {
            return null;
        }

        var value = property.GetValue(sample);
        return value switch
        {
            null => null,
            bool flag => flag ? "true" : "false",
            string { Length: 0 } => null,
            string text => text,
            Enum member => member.ToString(),
            IFormattable number when property.PropertyType.IsPrimitive || Nullable.GetUnderlyingType(property.PropertyType)?.IsPrimitive == true => number.ToString(null, CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    private static string[] EnumValues(Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        return target.IsEnum ? Enum.GetNames(target) : [];
    }

    /// <summary>类型的 C# 写法（<c>string?</c>、<c>IReadOnlyList&lt;NpOption&gt;</c>、<c>EventCallback&lt;bool&gt;</c>）。</summary>
    private static string TypeName(Type type, NullabilityInfo? nullability)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner)
        {
            return TypeName(inner, null) + "?";
        }

        var name = type switch
        {
            _ when type == typeof(bool) => "bool",
            _ when type == typeof(string) => "string",
            _ when type == typeof(int) => "int",
            _ when type == typeof(long) => "long",
            _ when type == typeof(double) => "double",
            _ when type == typeof(decimal) => "decimal",
            _ when type == typeof(object) => "object",
            _ when type.IsArray => TypeName(type.GetElementType()!, null) + "[]",
            _ when type.IsGenericType => GenericName(type),
            _ => type.Name,
        };
        return !type.IsValueType && nullability?.ReadState == NullabilityState.Nullable && type != typeof(RenderFragment) && !typeof(Delegate).IsAssignableFrom(type) ? name + "?" : name;
    }

    private static string GenericName(Type type)
    {
        var name = type.Name;
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        var builder = new StringBuilder(tick < 0 ? name : name[..tick]).Append('<');
        builder.AppendJoin(", ", type.GetGenericArguments().Select(static a => TypeName(a, null)));
        return builder.Append('>').ToString();
    }

    /// <summary>XML 文档里的类型名：命名空间 + 类型名，嵌套类型用点分隔。</summary>
    private static string MemberTypeName(Type type) => (type.FullName ?? type.Name).Replace('+', '.');

    private static IReadOnlyDictionary<string, IReadOnlyList<UiDocRun>> LoadDocs(Assembly assembly)
    {
        var map = new Dictionary<string, IReadOnlyList<UiDocRun>>(StringComparer.Ordinal);
        var location = string.IsNullOrEmpty(assembly.Location) ? null : Path.ChangeExtension(assembly.Location, ".xml");
        if (location is null || !File.Exists(location))
        {
            return map;
        }

        try
        {
            var document = XDocument.Load(location);
            foreach (var member in document.Descendants("member"))
            {
                if (member.Attribute("name")?.Value is { } key && key.StartsWith("P:", StringComparison.Ordinal) && member.Element("summary") is { } summary)
                {
                    map[key] = Runs(summary);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            // 文档读不了：参数表只列名字与类型
        }

        return map;
    }

    /// <summary>summary 拆成一段段文字与代码：<c>&lt;c&gt;</c>、<c>&lt;see cref&gt;</c>、<c>&lt;see langword&gt;</c> 作代码，其余是文字。</summary>
    private static List<UiDocRun> Runs(XElement summary)
    {
        var runs = new List<UiDocRun>();
        foreach (var node in summary.Nodes())
        {
            switch (node)
            {
                case XText text:
                    Add(runs, Collapse(text.Value), false);
                    break;
                case XElement { Name.LocalName: "c" } code:
                    Add(runs, Collapse(code.Value).Trim(), true);
                    break;
                case XElement { Name.LocalName: "see" } see:
                    var target = see.Attribute("langword")?.Value ?? see.Attribute("cref")?.Value ?? "";
                    Add(runs, target[(target.LastIndexOfAny(['.', ':']) + 1)..], true);
                    break;
                case XElement other:
                    Add(runs, Collapse(other.Value), false);
                    break;
            }
        }

        if (runs.Count > 0)
        {
            runs[0] = runs[0] with { Text = runs[0].Text.TrimStart() };
            runs[^1] = runs[^1] with { Text = runs[^1].Text.TrimEnd() };
        }

        return runs;
    }

    private static void Add(List<UiDocRun> runs, string text, bool code)
    {
        if (text.Length > 0)
        {
            runs.Add(new UiDocRun(text, code));
        }
    }

    private static string Collapse(string value) => Whitespace().Replace(value, " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

/// <summary>参数表的一行。</summary>
/// <param name="Name">参数名。</param>
/// <param name="Type">类型的 C# 写法。</param>
/// <param name="Values">枚举类型的全部取值；不是枚举为空。</param>
/// <param name="Default">缺省值；没有可写的为 <see langword="null"/>。</param>
/// <param name="Required">必填（<see cref="EditorRequiredAttribute"/>）。</param>
/// <param name="Summary">说明。</param>
internal sealed record UiParam(string Name, string Type, IReadOnlyList<string> Values, string? Default, bool Required, IReadOnlyList<UiDocRun> Summary);

/// <summary>说明里的一段：文字或代码。</summary>
/// <param name="Text">内容。</param>
/// <param name="Code">是不是代码。</param>
internal sealed record UiDocRun(string Text, bool Code);
