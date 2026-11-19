using System.Globalization;
using System.Text.Json;
using NetPress.Contents.Fields;
using NetPress.Media;

namespace NetPress.Transfer.Wxr;

/// <summary>源站 ID 必须通过本次导入的映射解析，不能当作目标站的内容 ID。</summary>
internal sealed record WxrReferenceField(FieldDefinition Field, IReadOnlyList<(long Id, string? Type)> Targets)
{
    private bool Multiple => Field.Setting("multiple") is { ValueKind: JsonValueKind.True };

    internal static WxrReferenceField? Read(FieldDefinition field, Dictionary<string, JsonElement> values, ILookup<string, string> meta)
    {
        if (field.Type is not (FieldTypes.Media or FieldTypes.Relation))
            return null;
        var multiple = field.Setting("multiple") is { ValueKind: JsonValueKind.True };
        var targets = new List<(long, string?)>();
        if (values.Remove(field.Name, out var backup))
        {
            if (multiple && backup.ValueKind == JsonValueKind.Array)
            {
                foreach (var link in backup.EnumerateArray())
                    targets.Add(ReadBackup(link));
            }
            else
            {
                targets.Add(ReadBackup(backup));
            }
        }
        else if (WxrPublicFields.IsPublic(field.Name) && meta.Contains(field.Name))
        {
            var rows = meta[field.Name];
            foreach (var row in multiple ? WxrMetaValues.ReadList(rows) : rows.Take(1).Select(WxrMetaValues.ReadString))
                targets.Add((long.TryParse(row, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0, null));
        }
        else
        {
            return null;
        }
        return new WxrReferenceField(field, targets);
    }

    private static (long, string?) ReadBackup(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            return (number, null);
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("id", out var id) &&
            id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out number) &&
            value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
        {
            return (number, type.GetString());
        }
        return (0, null);
    }

    internal JsonElement? Resolve(IReadOnlyDictionary<long, ContentLink> mapping, out int missing,
        IReadOnlyDictionary<long, ContentLink>? reserved = null)
    {
        var expected = Field.Type == FieldTypes.Media ? MediaContentType.Name : Field.Setting("target")?.GetString();
        var links = new List<ContentLink>();
        foreach (var (id, type) in Targets)
        {
            var link = reserved?.GetValueOrDefault(id) ?? mapping.GetValueOrDefault(id);
            if (id > 0 && link is not null &&
                (expected is null || expected == link.Type) && (type is null || type == link.Type))
            {
                links.Add(link);
            }
        }
        missing = Targets.Count - links.Count;
        if (Multiple && (links.Count > 0 || missing == 0))
            return JsonSerializer.SerializeToElement(links.ToArray(), FieldJsonContext.Default.ContentLinkArray);
        if (links.Count == 0)
            return null;
        return Field.Type == FieldTypes.Media
            ? JsonSerializer.SerializeToElement(links[0].Id, FieldJsonContext.Default.Int64)
            : JsonSerializer.SerializeToElement(links[0], FieldJsonContext.Default.ContentLink);
    }

    internal static IEnumerable<string> Export(FieldDefinition field, JsonElement value)
    {
        if (field.Type == FieldTypes.Media)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var mediaId) && mediaId > 0)
                yield return mediaId.ToString(CultureInfo.InvariantCulture);
            yield break;
        }
        foreach (var link in value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : (IEnumerable<JsonElement>)[value])
        {
            if (link.ValueKind == JsonValueKind.Object && ReadBackup(link) is ( > 0 and var id, _))
                yield return id.ToString(CultureInfo.InvariantCulture);
        }
    }
}
