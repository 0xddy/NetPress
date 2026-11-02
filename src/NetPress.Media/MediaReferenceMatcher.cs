using System.Globalization;
using System.Text.Json;
using AngleSharp.Html.Parser;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Fields;

namespace NetPress.Media;

/// <summary>在已保存的文章中辨认附件。只读 schema 声明的媒体、网址或富文本，普通数值和纯文本不构成引用。</summary>
internal sealed class MediaReferenceMatcher(long id, Uri site, IEnumerable<string> urls, IBlockRegistry blocks)
{
    private readonly HashSet<string> _urls = urls.Select(url => Address(site, url)).OfType<string>().ToHashSet(StringComparer.Ordinal);

    internal (List<string> Fields, List<string> Blocks) Find(Content content, ContentTypeDefinition type)
    {
        var fields = new List<string>();
        foreach (var field in type.Fields)
        {
            if (!content.Fields.TryGetValue(field.Name, out var value))
                continue;
            if (field.Type switch
            {
                FieldTypes.Media => IsId(value),
                FieldTypes.Url => MatchesUrl(value),
                FieldTypes.RichText => MatchesHtml(value),
                _ => false,
            })
            {
                fields.Add(field.Name);
            }
        }
        var positions = new List<string>();
        Visit(content.Body.Blocks, "");
        return (fields, positions);

        void Visit(IReadOnlyList<Block> children, string parent)
        {
            for (var i = 0; i < children.Count; i++)
            {
                var block = children[i];
                var position = parent + (i + 1).ToString(CultureInfo.InvariantCulture);
                if (Matches(block))
                    positions.Add(position);
                Visit(block.Children, position + ".");
            }
        }
    }

    private bool Matches(Block block)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs)
            return false;
        foreach (var attribute in blocks.Find(block.Type)?.Attributes ?? [])
        {
            if (!attrs.TryGetProperty(attribute.Name, out var value))
                continue;
            if (attribute.Type switch
            {
                BlockAttributeType.Media => IsId(value),
                BlockAttributeType.List when attribute.Items == BlockAttributeType.Media =>
                    value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(IsId),
                BlockAttributeType.Url => MatchesUrl(value),
                BlockAttributeType.RichText => MatchesHtml(value),
                _ => false,
            })
            {
                return true;
            }
        }
        if (attrs.TryGetProperty("backgroundImage", out var background) && background.ValueKind == JsonValueKind.Object &&
            (background.TryGetProperty("id", out var asset) && IsId(asset) || background.TryGetProperty("url", out var image) && MatchesUrl(image)))
        {
            return true;
        }
        if (block.Type is "core/freeform" or "core/html" && attrs.TryGetProperty("html", out var html))
            return MatchesHtml(html);
        if (block.Type == "core/image" && attrs.TryGetProperty("url", out var legacy))
            return MatchesUrl(legacy);
        if (block.Type == "core/list" && attrs.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            return items.EnumerateArray().Any(MatchesHtml);
        if (block.Type == "core/video" && attrs.TryGetProperty("tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array)
            return tracks.EnumerateArray().Any(track => track.ValueKind == JsonValueKind.Object && track.TryGetProperty("src", out var src) && MatchesUrl(src));
        if (block.Type == "core/table" && attrs.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
            return rows.EnumerateArray().Any(row => row.ValueKind == JsonValueKind.Object && row.TryGetProperty("cells", out var cells) && cells.ValueKind == JsonValueKind.Array && cells.EnumerateArray().Any(MatchesHtml));
        return false;
    }

    private bool IsId(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number == id;
    private bool MatchesUrl(JsonElement value) => value.ValueKind == JsonValueKind.String && MatchesUrl(value.GetString());
    private bool MatchesUrl(string? value) => Address(site, value) is { } url && _urls.Contains(url);

    private bool MatchesHtml(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } html || !html.Contains('<', StringComparison.Ordinal))
            return false;
        using var doc = new HtmlParser().ParseDocument(html);
        foreach (var el in doc.QuerySelectorAll("[src],[href],[poster],[srcset]"))
        {
            if (MatchesUrl(el.GetAttribute("src")) || MatchesUrl(el.GetAttribute("href")) || MatchesUrl(el.GetAttribute("poster")))
                return true;
            if (el.GetAttribute("srcset") is { } set && set.Split(',').Any(entry => MatchesUrl(entry.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())))
                return true;
        }
        return false;
    }

    private static string? Address(Uri site, string? value) =>
        !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(site, value.Trim(), out var address) && address.Scheme is "http" or "https" && address.UserInfo.Length == 0
            ? address.GetLeftPart(UriPartial.Path) : null;
}
