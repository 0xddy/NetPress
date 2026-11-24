using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Users;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    /// <inheritdoc />
    public async Task<string[]> ListPublicCustomFieldKeysAsync(string targetType, CancellationToken cancellationToken = default)
    {
        if (_types.Find(targetType) is not { } target || !target.Has(ContentFeature.CustomFields))
            return [];

        var types = _types.All.Where(static type => type.IsPublic && type.Has(ContentFeature.CustomFields)).Select(static type => type.Name).ToArray();
        if (types.Length == 0)
            return [];

        var isMySql = _db.Database.ProviderName == PluginColumnTypes.MySqlProvider;
        var query = new ContentQuery { Types = types, Statuses = [ContentStatus.Published] };
        var rows = BuildRows(query, _currentUser?.Principal ?? NetPressClaims.SystemPrincipal, [], applyStatuses: true)
            .Where(row => types.Contains(row.Type) && row.Status == ContentStatus.Published &&
                EF.Property<string?>(row, nameof(ContentRecord.Password)) == null &&
                (isMySql
                    ? ContentSearchFunctions.JsonLength(EF.Property<string>(row, nameof(ContentRecord.CustomFields))) > 0
                    : EF.Property<string>(row, nameof(ContentRecord.CustomFields)) != "{}"))
            .OrderByDescending(static row => row.Id)
            .Select(static row => EF.Property<string>(row, nameof(ContentRecord.CustomFields)))
            .Take(200);
        const int limit = 30;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var json in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            using var document = JsonDocument.Parse(json);
            foreach (var field in document.RootElement.EnumerateObject())
            {
                if (IsCustomFieldKey(target, field.Name) && keys.Add(field.Name) && keys.Count == limit)
                    return [.. keys.Order(StringComparer.Ordinal)];
            }
        }

        return [.. keys.Order(StringComparer.Ordinal)];
    }

    private static bool IsCustomFieldKey(ContentTypeDefinition type, string key) =>
        key.Length is > 0 and <= 255 && !key.StartsWith('_') && !key.Any(char.IsControl) && !type.Fields.Any(field => field.Name == key);

    // 与声明字段分开校验，不让任意键变成内部配置、附件或关系字段。
    private static (IReadOnlyDictionary<string, IReadOnlyList<string>> Values, IReadOnlyList<string> Errors) NormalizeCustomFields(
        ContentTypeDefinition type, IReadOnlyDictionary<string, IReadOnlyList<string>> submitted)
    {
        var values = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var errors = new List<string>();
        var rows = 0;
        var characters = 0L;
        if (submitted.Count > 256)
            return (values, ["自定义字段不能超过 256 个键"]);
        foreach (var pair in submitted)
        {
            var key = pair.Key.Trim();
            if (!IsCustomFieldKey(type, key))
            {
                errors.Add($"自定义字段键「{key}」无效、受保护或已由内容类型声明");
                continue;
            }
            if (pair.Value is null || pair.Value.Any(static value => value is null || value.Length > 65536))
            {
                errors.Add($"自定义字段「{key}」必须是每项不超过 65536 字符的文本列表");
                continue;
            }
            rows += pair.Value.Count;
            characters += key.Length + pair.Value.Sum(static value => (long)value.Length);
            if (rows > 1024 || characters > 1048576)
            {
                errors.Add("自定义字段合计不能超过 1024 个值或 1048576 字符");
                break;
            }
            if (pair.Value.Count > 0 && !values.TryAdd(key, pair.Value.ToArray()))
                errors.Add($"自定义字段键「{key}」归一化后重复");
        }
        return (values, errors);
    }

    private static string SerializeCustomFields(IReadOnlyDictionary<string, IReadOnlyList<string>> values) =>
        JsonSerializer.Serialize(values.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(static pair => pair.Key, static pair => pair.Value.ToArray(), StringComparer.Ordinal), CustomFieldsJsonContext.Default.Values);

    private static Dictionary<string, IReadOnlyList<string>> DeserializeCustomFields(string json) =>
        (JsonSerializer.Deserialize(json, CustomFieldsJsonContext.Default.Values) ?? [])
            .ToDictionary(static pair => pair.Key, static pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal);
}

[JsonSerializable(typeof(Dictionary<string, string[]>), TypeInfoPropertyName = "Values")]
internal sealed partial class CustomFieldsJsonContext : JsonSerializerContext;
