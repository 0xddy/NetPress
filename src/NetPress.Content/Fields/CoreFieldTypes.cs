using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Contents.Fields;

/// <summary>字段类型的公共部分：类型名、索引类型、从设置读数字。</summary>
public abstract class FieldTypeBase(string name, FieldIndexKind indexKind) : IFieldType
{
    /// <inheritdoc />
    public string Name { get; } = name;

    /// <inheritdoc />
    public FieldIndexKind IndexKind { get; } = indexKind;

    /// <inheritdoc />
    public abstract JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors);

    /// <inheritdoc />
    public virtual IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context) => [];

    /// <summary>把 .NET 值序列化成 <see cref="JsonElement"/>。</summary>
    /// <param name="value">值。</param>
    /// <returns>JSON 值。</returns>
    protected static JsonElement ToElement(object? value)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value, FieldJsonContext.Default.Options.GetTypeInfo(value?.GetType() ?? typeof(object))));
        return document.RootElement.Clone();
    }

    /// <summary>读设置里的小数。</summary>
    /// <param name="definition">字段定义。</param>
    /// <param name="name">设置名。</param>
    /// <returns>值；没有为 <see langword="null"/>。</returns>
    protected static decimal? Setting(FieldDefinition definition, string name) =>
        definition.Setting(name) is { ValueKind: JsonValueKind.Number } element && element.TryGetDecimal(out var value) ? value : null;

    /// <summary>读设置里的整数。</summary>
    /// <param name="definition">字段定义。</param>
    /// <param name="name">设置名。</param>
    /// <returns>值；没有为 <see langword="null"/>。</returns>
    protected static int? IntSetting(FieldDefinition definition, string name) =>
        definition.Setting(name) is { ValueKind: JsonValueKind.Number } element && element.TryGetInt32(out var value) ? value : null;

    /// <summary>字段名加上标签，用于错误消息。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>如「开始时间（starts_at）」。</returns>
    protected static string Describe(FieldContext context) => $"{context.Definition.Label}（{context.Definition.Name}）";
}

/// <summary>单行文本：字符串，可限制最大长度；索引为文本（截到 500 字符）。</summary>
public sealed class TextFieldType(string name = FieldTypes.Text, FieldIndexKind indexKind = FieldIndexKind.Text) : FieldTypeBase(name, indexKind)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{Describe(context)}必须是文本");
            return value;
        }

        var text = value.GetString() ?? "";
        if (IntSetting(context.Definition, "maxLength") is { } maxLength && text.Length > maxLength)
        {
            errors.Add($"{Describe(context)}最多 {maxLength} 个字符");
        }

        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (IndexKind == FieldIndexKind.Text && value.ValueKind == JsonValueKind.String && value.GetString() is { } text)
        {
            yield return FieldIndexValue.OfText(text.Length > 500 ? text[..500] : text);
        }
    }
}

/// <summary>整数：JSON 数字（无小数）或整数字符串；可限制范围；索引为数字。</summary>
public sealed class IntegerFieldType() : FieldTypeBase(FieldTypes.Integer, FieldIndexKind.Number)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        long number;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var parsed))
        {
            number = parsed;
        }
        else if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fromText))
        {
            number = fromText;
        }
        else
        {
            errors.Add($"{Describe(context)}必须是整数");
            return value;
        }

        if (Setting(context.Definition, "min") is { } min && number < min)
        {
            errors.Add($"{Describe(context)}不能小于 {min}");
        }

        if (Setting(context.Definition, "max") is { } max && number > max)
        {
            errors.Add($"{Describe(context)}不能大于 {max}");
        }

        return ToElement(number);
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            yield return FieldIndexValue.OfNumber(number);
        }
    }
}

/// <summary>小数：JSON 数字或数字字符串；可限制范围；索引为数字。</summary>
public sealed class DecimalFieldType() : FieldTypeBase(FieldTypes.Decimal, FieldIndexKind.Number)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        decimal number;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var parsed))
        {
            number = parsed;
        }
        else if (value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var fromText))
        {
            number = fromText;
        }
        else
        {
            errors.Add($"{Describe(context)}必须是数字");
            return value;
        }

        if (Setting(context.Definition, "min") is { } min && number < min)
        {
            errors.Add($"{Describe(context)}不能小于 {min}");
        }

        if (Setting(context.Definition, "max") is { } max && number > max)
        {
            errors.Add($"{Describe(context)}不能大于 {max}");
        }

        return ToElement(number);
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
        {
            yield return FieldIndexValue.OfNumber(number);
        }
    }
}

/// <summary>布尔：JSON 布尔或 "true" / "false"；索引为数字 1 / 0。</summary>
public sealed class BooleanFieldType() : FieldTypeBase(FieldTypes.Boolean, FieldIndexKind.Number)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value;
        }

        if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed))
        {
            return ToElement(parsed);
        }

        errors.Add($"{Describe(context)}必须是布尔值");
        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            yield return FieldIndexValue.OfNumber(value.GetBoolean() ? 1 : 0);
        }
    }
}

/// <summary>日期时间：ISO 8601 字符串，归一化成带偏移的往返格式；索引为时间（UTC）。</summary>
public sealed class DateTimeFieldType() : FieldTypeBase(FieldTypes.DateTime, FieldIndexKind.Time)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var parsed))
        {
            return ToElement(parsed.ToString("O", CultureInfo.InvariantCulture));
        }

        errors.Add($"{Describe(context)}必须是 ISO 8601 日期时间，如 2026-11-01T19:00:00+08:00");
        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            yield return FieldIndexValue.OfTime(parsed);
        }
    }
}

/// <summary>日期：<c>yyyy-MM-dd</c>；索引为当天零点（UTC）。</summary>
public sealed class DateFieldType() : FieldTypeBase(FieldTypes.Date, FieldIndexKind.Time)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return ToElement(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        errors.Add($"{Describe(context)}必须是 yyyy-MM-dd 格式的日期");
        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            yield return FieldIndexValue.OfTime(new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        }
    }
}

/// <summary>选项：单选为字符串、多选为字符串数组，值必须在声明的可选值里；索引为文本（多选每个值一行）。</summary>
public sealed class SelectFieldType() : FieldTypeBase(FieldTypes.Select, FieldIndexKind.Text)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        var settings = context.Definition.Settings is { } element ? JsonSerializer.Deserialize(element, FieldJsonContext.Default.SelectSettings) : null;
        var options = settings?.Options ?? [];
        var multiple = settings?.Multiple == true;
        if (multiple)
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                errors.Add($"{Describe(context)}必须是选项数组");
                return value;
            }

            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !options.Contains(item.GetString(), StringComparer.Ordinal))
                {
                    errors.Add($"{Describe(context)}的值「{item}」不在可选项里");
                }
            }

            return value;
        }

        if (value.ValueKind != JsonValueKind.String || !options.Contains(value.GetString(), StringComparer.Ordinal))
        {
            errors.Add($"{Describe(context)}的值「{value}」不在可选项里");
        }

        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } single)
        {
            yield return FieldIndexValue.OfText(single.Length > 500 ? single[..500] : single);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                {
                    yield return FieldIndexValue.OfText(text.Length > 500 ? text[..500] : text);
                }
            }
        }
    }
}

/// <summary>媒体引用：正整数媒体 ID；索引为引用。存在性校验随媒体模块加入。</summary>
public sealed class MediaFieldType() : FieldTypeBase(FieldTypes.Media, FieldIndexKind.Reference)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0)
        {
            return value;
        }

        errors.Add($"{Describe(context)}必须是媒体 ID");
        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id))
        {
            yield return FieldIndexValue.OfReference(id);
        }
    }
}

/// <summary>内容关联：<c>{ "type": "...", "id": n }</c>，多个时为数组；可限定目标类型；索引为引用（每个关联一行）。</summary>
public sealed class RelationFieldType() : FieldTypeBase(FieldTypes.Relation, FieldIndexKind.Reference)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        var settings = context.Definition.Settings is { } element ? JsonSerializer.Deserialize(element, FieldJsonContext.Default.RelationSettings) : null;
        var multiple = settings?.Multiple == true;
        if (multiple != (value.ValueKind == JsonValueKind.Array))
        {
            errors.Add(multiple ? $"{Describe(context)}必须是关联数组" : $"{Describe(context)}必须是一个关联对象");
            return value;
        }

        IEnumerable<JsonElement> links = multiple ? value.EnumerateArray() : [value];
        foreach (var link in links)
        {
            if (link.ValueKind != JsonValueKind.Object
                || !link.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                || !link.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || number <= 0)
            {
                errors.Add($"{Describe(context)}的关联必须是 {{ \"type\": \"...\", \"id\": n }}");
            }
            else if (settings?.Target is { } target && type.GetString() != target)
            {
                errors.Add($"{Describe(context)}只能关联 {target}，不能关联 {type.GetString()}");
            }
        }

        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        IEnumerable<JsonElement> links = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [value];
        foreach (var link in links)
        {
            if (link.ValueKind == JsonValueKind.Object && link.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var number))
            {
                yield return FieldIndexValue.OfReference(number);
            }
        }
    }
}

/// <summary>邮箱：合法的邮件地址；索引为文本（小写）。</summary>
public sealed class EmailFieldType() : FieldTypeBase(FieldTypes.Email, FieldIndexKind.Text)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text && MailAddress.TryCreate(text.Trim(), out var address) && address.Address == text.Trim())
        {
            return ToElement(text.Trim());
        }

        errors.Add($"{Describe(context)}必须是邮箱地址");
        return value;
    }

    /// <inheritdoc />
    public override IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context)
    {
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text)
        {
            yield return FieldIndexValue.OfText(text.ToLowerInvariant());
        }
    }
}

/// <summary>网址：http / https 绝对地址；不索引。</summary>
public sealed class UrlFieldType() : FieldTypeBase(FieldTypes.Url, FieldIndexKind.None)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind == JsonValueKind.String && Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            return value;
        }

        errors.Add($"{Describe(context)}必须是 http 或 https 开头的网址");
        return value;
    }
}

/// <summary>颜色：<c>#rgb</c> 或 <c>#rrggbb</c>，归一化为小写；不索引。</summary>
public sealed partial class ColorFieldType() : FieldTypeBase(FieldTypes.Color, FieldIndexKind.None)
{
    /// <inheritdoc />
    public override JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors)
    {
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text && ColorPattern().IsMatch(text))
        {
            return ToElement(text.ToLowerInvariant());
        }

        errors.Add($"{Describe(context)}必须是 #rrggbb 形式的颜色");
        return value;
    }

    [GeneratedRegex("^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();
}

/// <summary>核心字段类型的清单。</summary>
public static class CoreFieldTypes
{
    /// <summary>全部核心类型的新实例。</summary>
    /// <returns>字段类型。</returns>
    public static IReadOnlyList<IFieldType> Create() =>
    [
        new TextFieldType(),
        new TextFieldType(FieldTypes.Textarea, FieldIndexKind.None),
        new TextFieldType(FieldTypes.RichText, FieldIndexKind.None),
        new IntegerFieldType(),
        new DecimalFieldType(),
        new BooleanFieldType(),
        new DateTimeFieldType(),
        new DateFieldType(),
        new SelectFieldType(),
        new MediaFieldType(),
        new RelationFieldType(),
        new EmailFieldType(),
        new UrlFieldType(),
        new ColorFieldType(),
    ];
}
