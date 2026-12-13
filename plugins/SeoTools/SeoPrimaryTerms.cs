using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;

namespace NetPress.Plugins.SeoTools;

/// <summary>为已关联的层级术语保留每个分类法的首选值。</summary>
internal static class SeoPrimaryTerms
{
    private const string Prefix = "seo_primary_";
    private const string LongPrefix = "seo_pt_";
    private const int MaxStandardTaxonomyLength = 48;

    private static readonly JsonElement PrimaryFieldSettings = JsonSerializer.SerializeToElement(
        new Dictionary<string, object?> { ["min"] = 1L },
        FieldJsonContext.Default.DictionaryStringObject);

    /// <summary>将合法分类法名确定性映射为唯一且合法的内容字段名（无碰撞、无哈希截断）。</summary>
    public static bool TryFieldName(string? taxonomy, out string fieldName)
    {
        if (!ContentTypeNames.IsValid(taxonomy))
        {
            fieldName = "";
            return false;
        }

        var normalized = taxonomy.Replace('-', '_');
        fieldName = (taxonomy.Length <= MaxStandardTaxonomyLength ? Prefix : LongPrefix) + normalized;
        return true;
    }

    /// <summary>返回分类法对应的首选术语字段名；分类法名不合法时抛异常。</summary>
    public static string FieldName(string taxonomy)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        return TryFieldName(taxonomy, out var fieldName)
            ? fieldName
            : throw new ArgumentException($"分类法名「{taxonomy}」不合法", nameof(taxonomy));
    }

    /// <summary>判断字段名是否属于首选术语字段命名空间。</summary>
    public static bool IsPrimaryFieldName(string name) =>
        name.StartsWith(Prefix, StringComparison.Ordinal) || name.StartsWith(LongPrefix, StringComparison.Ordinal);

    /// <summary>构造首选术语整数字段定义，使用分类法标识作无 JS 降级标签并保留本地化帮助说明。</summary>
    public static FieldDefinition CreateField(string taxonomy, string fieldName) => new()
    {
        Name = fieldName,
        Label = taxonomy,
        Description = "Primary term ID",
        Type = FieldTypes.Integer,
        Settings = PrimaryFieldSettings,
    };

    /// <summary>枚举构建期应为内容类型声明的层级分类法及其目标字段名。</summary>
    public static IReadOnlyList<(TaxonomyDefinition Taxonomy, string FieldName)> CandidatesFor(
        ContentTypeDefinition type,
        IReadOnlyList<TaxonomyDefinition> taxonomies) =>
        [.. taxonomies
            .Where(taxonomy => taxonomy.Hierarchical && taxonomy.ShowInAdmin && taxonomy.AppliesTo(type))
            .Select(static taxonomy => (taxonomy, FieldName(taxonomy.Name)))];

    /// <summary>返回内容类型上实际已声明的首选术语字段映射（分类法名 → 字段名）。</summary>
    public static Dictionary<string, string> FieldsFor(ContentTypeDefinition type, ITaxonomyRegistry taxonomies) =>
        CandidatesFor(type, taxonomies.All)
            .Where(item => type.Field(item.FieldName) is { Type: FieldTypes.Integer })
            .ToDictionary(static item => item.Taxonomy.Name, static item => item.FieldName, StringComparer.Ordinal);

    public static long Choose(Content content, string taxonomy, long fallback)
    {
        if (!TryFieldName(taxonomy, out var key))
            return fallback;
        return content.Fields.TryGetValue(key, out var field) && field.ValueKind == JsonValueKind.Number
            && field.TryGetInt64(out var selected) && content.Terms.TryGetValue(taxonomy, out var assigned) && assigned.Contains(selected)
            ? selected : fallback;
    }

    public static ValueTask<ContentDraft> NormalizeAsync(ContentDraft draft, ContentRef _, HookContext context)
    {
        if (!draft.Fields.Keys.Any(IsPrimaryFieldName))
            return ValueTask.FromResult(draft);
        var type = context.Services.GetRequiredService<IContentTypeRegistry>().Find(draft.Type);
        if (type is null || !SeoToolsPlugin.IsManagedType(type))
            return ValueTask.FromResult(draft);

        var allowed = FieldsFor(type, context.Services.GetRequiredService<ITaxonomyRegistry>());
        Dictionary<string, JsonElement>? adjusted = null;
        foreach (var (taxonomy, name) in allowed)
        {
            if (!draft.Fields.TryGetValue(name, out var value))
                continue;
            var id = value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number
                : value.ValueKind == JsonValueKind.String
                  && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var textId) ? textId : 0;
            if (id > 0 && draft.Terms.TryGetValue(taxonomy, out var ids) && ids.Contains(id))
                continue;
            adjusted ??= new(draft.Fields, StringComparer.Ordinal);
            adjusted.Remove(name);
        }

        return ValueTask.FromResult(adjusted is null ? draft : draft with { Fields = adjusted });
    }
}
