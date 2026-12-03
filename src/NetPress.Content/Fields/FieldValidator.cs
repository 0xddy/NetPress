using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;

namespace NetPress.Contents.Fields;

/// <summary>校验与归一化的结果。</summary>
/// <param name="Fields">归一化后的字段值（含默认值；空值去掉）。</param>
/// <param name="Errors">问题；为空表示通过。</param>
public sealed record FieldValidationResult(IReadOnlyDictionary<string, JsonElement> Fields, IReadOnlyList<string> Errors);

/// <summary>
/// 按内容类型的字段定义校验提交的字段值：未声明的字段拒绝；缺省的补默认值；必填的不能缺；每个值交给字段类型归一化；
/// 富文本字段按块级白名单清洗。保存时由 <see cref="ContentStore"/> 调用。
/// </summary>
public sealed class FieldValidator(IFieldTypeRegistry fieldTypes, IRichTextSanitizer sanitizer)
{
    /// <summary>按内容类型的字段定义校验并归一化。</summary>
    /// <param name="type">内容类型定义。</param>
    /// <param name="submitted">提交的字段值。</param>
    /// <param name="stored">已保存的字段值，用于保留目前未登记的字段。</param>
    /// <returns>结果。</returns>
    public FieldValidationResult Validate(ContentTypeDefinition type, IReadOnlyDictionary<string, JsonElement> submitted,
        IReadOnlyDictionary<string, JsonElement>? stored = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Validate($"内容类型 {type.Name}", type.Name, type.Fields, submitted, stored);
    }

    /// <summary>按一组字段定义校验并归一化（内容类型、分类法的术语都用它）。</summary>
    /// <param name="ownerLabel">错误消息里的归属，如「内容类型 post」「分类法 category」。</param>
    /// <param name="ownerName">归属名，给字段类型的上下文。</param>
    /// <param name="definitions">字段定义。</param>
    /// <param name="submitted">提交的字段值。</param>
    /// <param name="stored">已保存的字段值，用于保留目前未登记的字段。</param>
    /// <returns>结果。</returns>
    public FieldValidationResult Validate(string ownerLabel, string ownerName, IReadOnlyList<FieldDefinition> definitions,
        IReadOnlyDictionary<string, JsonElement> submitted, IReadOnlyDictionary<string, JsonElement>? stored = null)
    {
        ArgumentNullException.ThrowIfNull(ownerLabel);
        ArgumentNullException.ThrowIfNull(ownerName);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(submitted);
        var errors = new List<string>();
        var normalized = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        // 插件停用时保留上次已保存的字段，允许普通内容继续编辑；未知字段仍不可新增或修改。
        if (stored is not null)
        {
            foreach (var (name, value) in stored)
            {
                if (!definitions.Any(definition => definition.Name == name))
                    normalized.Add(name, value);
            }
        }

        foreach (var (name, value) in submitted)
        {
            if (!definitions.Any(d => d.Name == name) && (!normalized.TryGetValue(name, out var previous) || !JsonElement.DeepEquals(previous, value)))
            {
                errors.Add($"{ownerLabel} 没有声明字段「{name}」");
            }
        }

        foreach (var definition in definitions)
        {
            var fieldType = fieldTypes.Find(definition.Type);
            if (fieldType is null)
            {
                errors.Add($"字段「{definition.Name}」的类型 {definition.Type} 没有注册");
                continue;
            }

            var present = submitted.TryGetValue(definition.Name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
            if (!present)
            {
                if (definition.Default is { } fallback)
                {
                    normalized[definition.Name] = fallback;
                }
                else if (definition.Required)
                {
                    errors.Add($"{definition.Label}（{definition.Name}）是必填的");
                }

                continue;
            }

            var context = new FieldContext(definition, ownerName);
            var count = errors.Count;
            var result = fieldType.Normalize(value, context, errors);
            if (errors.Count == count)
            {
                if (definition.Type == FieldTypes.RichText && result.ValueKind == JsonValueKind.String)
                {
                    result = JsonSerializer.SerializeToElement(sanitizer.SanitizeBlock(result.GetString() ?? ""), FieldJsonContext.Default.String);
                }

                normalized[definition.Name] = result;
            }
        }

        return new FieldValidationResult(normalized, errors);
    }

    /// <summary>从归一化后的字段值提取索引行。</summary>
    /// <param name="type">内容类型定义。</param>
    /// <param name="fields">归一化后的字段值。</param>
    /// <returns>字段名与索引值。</returns>
    public IEnumerable<(string Field, FieldIndexValue Value)> IndexValues(ContentTypeDefinition type, IReadOnlyDictionary<string, JsonElement> fields)
    {
        ArgumentNullException.ThrowIfNull(type);
        return IndexValues(type.Name, type.Fields, fields);
    }

    /// <summary>从归一化后的术语字段值提取索引行。</summary>
    /// <param name="taxonomy">分类法定义。</param>
    /// <param name="fields">归一化后的字段值。</param>
    /// <returns>字段名与索引值。</returns>
    public IEnumerable<(string Field, FieldIndexValue Value)> IndexValues(TaxonomyDefinition taxonomy, IReadOnlyDictionary<string, JsonElement> fields)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        return IndexValues(taxonomy.Name, taxonomy.Fields, fields);
    }

    /// <summary>从归一化后的字段值提取索引行（内容类型、分类法共用）。</summary>
    /// <param name="ownerName">归属名，给字段类型的上下文。</param>
    /// <param name="definitions">字段定义。</param>
    /// <param name="fields">归一化后的字段值。</param>
    /// <returns>字段名与索引值。</returns>
    public IEnumerable<(string Field, FieldIndexValue Value)> IndexValues(string ownerName, IReadOnlyList<FieldDefinition> definitions, IReadOnlyDictionary<string, JsonElement> fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerName);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(fields);
        foreach (var definition in definitions)
        {
            if (!definition.Indexed || fieldTypes.Find(definition.Type) is not { IndexKind: not FieldIndexKind.None } fieldType || !fields.TryGetValue(definition.Name, out var value))
            {
                continue;
            }

            foreach (var indexValue in fieldType.IndexValues(value, new FieldContext(definition, ownerName)))
            {
                yield return (definition.Name, indexValue);
            }
        }
    }

    /// <summary>某个字段的索引类型；字段不存在、未声明可查询或类型不可索引时为 <see cref="FieldIndexKind.None"/>。</summary>
    /// <param name="type">内容类型定义。</param>
    /// <param name="field">字段名。</param>
    /// <returns>索引类型。</returns>
    public FieldIndexKind IndexKindOf(ContentTypeDefinition type, string field)
    {
        ArgumentNullException.ThrowIfNull(type);
        return IndexKindOf(type.Field(field));
    }

    /// <summary>某个术语字段的索引类型；字段不存在、未声明可查询或类型不可索引时为 <see cref="FieldIndexKind.None"/>。</summary>
    /// <param name="taxonomy">分类法定义。</param>
    /// <param name="field">字段名。</param>
    /// <returns>索引类型。</returns>
    public FieldIndexKind IndexKindOf(TaxonomyDefinition taxonomy, string field)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        return IndexKindOf(taxonomy.Field(field));
    }

    private FieldIndexKind IndexKindOf(FieldDefinition? definition) =>
        definition is { Indexed: true } && fieldTypes.Find(definition.Type) is { } fieldType ? fieldType.IndexKind : FieldIndexKind.None;
}
