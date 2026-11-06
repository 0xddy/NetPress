using System.Globalization;
using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Media;

namespace NetPress.Transfer.Wxr;

/// <summary>音频附件的原生资料和公开字段往返，独立于原文件未改写的标签。</summary>
internal static class AudioAttachmentMetadata
{
    internal const string Key = "_wp_attachment_metadata";
    private static readonly (string Native, string Field)[] Fields =
    [
        ("artist", MediaContentType.ArtistField), ("album", MediaContentType.AlbumField),
        ("year", MediaContentType.YearField), ("track_number", MediaContentType.TrackNumberField),
        ("genre", MediaContentType.GenreField), ("length", MediaContentType.DurationField),
    ];

    internal static bool IsField(string name) => name is MediaContentType.ArtistField or MediaContentType.AlbumField or
        MediaContentType.YearField or MediaContentType.TrackNumberField or MediaContentType.GenreField or MediaContentType.DurationField;

    internal static string Export(Content content) => WxrMetaValues.WriteMap(Fields.ToDictionary(static pair => pair.Native,
        pair => content.Fields.TryGetValue(pair.Field, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" :
            value.ValueKind == JsonValueKind.Number ? value.GetRawText() : "" : "",
        StringComparer.Ordinal));

    internal static void Import(WxrItem item, Dictionary<string, JsonElement> fields)
    {
        if (WxrMetaValues.ReadMap(item.MetaValue(Key)) is not { } native)
            return;
        foreach (var (source, field) in Fields)
        {
            if (fields.ContainsKey(field) || !native.TryGetValue(source, out var value))
                continue;
            if (source is "year" or "length")
            {
                if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0)
                    fields[field] = JsonSerializer.SerializeToElement(number);
                else if (value.Length == 0)
                    fields[field] = JsonSerializer.SerializeToElement<object?>(null);
            }
            else
            {
                fields[field] = value.Length == 0 ? JsonSerializer.SerializeToElement<object?>(null) :
                    JsonSerializer.SerializeToElement(value, BlockTreeJsonContext.Default.String);
            }
        }
    }
}
