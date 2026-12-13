using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Contents.Fields;

/// <summary>可查询字段的索引落到哪一列（17「字段存储与查询」）。</summary>
public enum FieldIndexKind
{
    /// <summary>不可索引。</summary>
    None,

    /// <summary>文本列。</summary>
    Text,

    /// <summary>数字列。</summary>
    Number,

    /// <summary>时间列。</summary>
    Time,

    /// <summary>引用列（内容、术语、媒体、用户的 ID）。</summary>
    Reference,
}

/// <summary>一个字段值写进索引表的形状：按索引类型只有一列有值。多值字段（多选、多关联）产出多行。</summary>
/// <param name="Text">文本值。</param>
/// <param name="Number">数字值。</param>
/// <param name="Time">时间值（UTC）。</param>
/// <param name="Reference">引用 ID。</param>
public readonly record struct FieldIndexValue(string? Text = null, decimal? Number = null, DateTimeOffset? Time = null, long? Reference = null)
{
    /// <summary>文本。</summary>
    /// <param name="value">值。</param>
    /// <returns>索引值。</returns>
    public static FieldIndexValue OfText(string value) => new(Text: value);

    /// <summary>数字。</summary>
    /// <param name="value">值。</param>
    /// <returns>索引值。</returns>
    public static FieldIndexValue OfNumber(decimal value) => new(Number: value);

    /// <summary>时间。</summary>
    /// <param name="value">值。</param>
    /// <returns>索引值。</returns>
    public static FieldIndexValue OfTime(DateTimeOffset value) => new(Time: value.ToUniversalTime());

    /// <summary>引用。</summary>
    /// <param name="id">ID。</param>
    /// <returns>索引值。</returns>
    public static FieldIndexValue OfReference(long id) => new(Reference: id);
}

/// <summary>
/// 内容类型上的一个字段定义：名称、类型、校验、默认值、是否可查询。同一份定义驱动校验、索引、模板视图、API schema 与（后期的）后台表单。
/// 类型相关的设置（最大长度、范围、选项、关联目标）放在 <see cref="Settings"/> 里，由字段类型解释。
/// </summary>
public sealed record FieldDefinition
{
    /// <summary>字段名：小写字母开头，只含小写字母、数字、下划线；也是 JSON 里的键与模板里 <c>content.fields.x</c> 的名字。</summary>
    public required string Name { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>字段类型名，如 <c>text</c>、<c>datetime</c>，见 <see cref="FieldTypes"/>。</summary>
    public required string Type { get; init; }

    /// <summary>是否必填。</summary>
    public bool Required { get; init; }

    /// <summary>是否写入索引表以便查询与排序（字段类型必须可索引）。</summary>
    public bool Indexed { get; init; }

    /// <summary>默认值（JSON）；没有为 <see langword="null"/>。</summary>
    public JsonElement? Default { get; init; }

    /// <summary>说明，后台与 API 文档用。</summary>
    public string? Description { get; init; }

    /// <summary>类型相关的设置（JSON 对象）：<c>maxLength</c>、<c>min</c>、<c>max</c>、<c>options</c>、<c>multiple</c>、<c>target</c>……</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>读一个设置。</summary>
    /// <param name="name">设置名。</param>
    /// <returns>值；没有为 <see langword="null"/>。</returns>
    public JsonElement? Setting(string name) =>
        Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty(name, out var value) ? value : null;
}

/// <summary>核心字段类型名。</summary>
public static class FieldTypes
{
    /// <summary>单行文本。</summary>
    public const string Text = "text";

    /// <summary>多行纯文本。</summary>
    public const string Textarea = "textarea";

    /// <summary>行内富文本（受限 HTML，保存时清洗）。</summary>
    public const string RichText = "richtext";

    /// <summary>整数。</summary>
    [SuppressMessage("Naming", "CA1720:标识符包含类型名称", Justification = "字段类型名就叫 integer")]
    public const string Integer = "integer";

    /// <summary>小数。</summary>
    [SuppressMessage("Naming", "CA1720:标识符包含类型名称", Justification = "字段类型名就叫 decimal")]
    public const string Decimal = "decimal";

    /// <summary>布尔。</summary>
    public const string Boolean = "boolean";

    /// <summary>日期时间（ISO 8601，带偏移）。</summary>
    public const string DateTime = "datetime";

    /// <summary>日期（<c>yyyy-MM-dd</c>）。</summary>
    public const string Date = "date";

    /// <summary>选项（单选为字符串，多选为字符串数组）。</summary>
    public const string Select = "select";

    /// <summary>媒体引用（媒体 ID）。</summary>
    public const string Media = "media";

    /// <summary>内容关联（<c>{ "type": "...", "id": 1 }</c>，可多个）。</summary>
    public const string Relation = "relation";

    /// <summary>邮箱。</summary>
    public const string Email = "email";

    /// <summary>网址。</summary>
    public const string Url = "url";

    /// <summary>颜色（<c>#rrggbb</c>）。</summary>
    public const string Color = "color";
}

/// <summary>字段名的规则。</summary>
public static partial class FieldNames
{
    /// <summary>是否合法：小写字母开头，只含小写字母、数字、下划线，不超过 60 个字符。</summary>
    /// <param name="name">字段名。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool IsValid([NotNullWhen(true)] string? name) => name is not null && name.Length <= 60 && Pattern().IsMatch(name);

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
