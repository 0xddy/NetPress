using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetPress.Contents;

namespace NetPress.Blocks;

/// <summary>站点创建的模板部件。显示名可改，主题内的引用别名保持稳定。</summary>
public static class TemplatePartContent
{
    /// <summary>独立模板部件的内部内容类型。</summary>
    public const string Type = "template-part";

    /// <summary>部件所属主题字段。</summary>
    public const string ThemeField = "part_theme";

    /// <summary>模板区块使用的引用别名字段。</summary>
    public const string SlugField = "part_slug";

    /// <summary>部件用途字段。</summary>
    public const string AreaField = "part_area";

    /// <summary>内容表里的稳定唯一别名。不同主题可以使用同一个引用别名。</summary>
    public static string StorageSlug(string theme, string slug) =>
        "part-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(theme + "//" + slug)));

    /// <summary>读取当前主题中可用于模板的已发布部件标识。</summary>
    public static (string Slug, string Area)? Identify(Content content, string theme)
    {
        if (content is not { Type: Type, Status: ContentStatus.Published, Password: null or "" } || Read(content.Fields, ThemeField) != theme)
            return null;

        var slug = Read(content.Fields, SlugField);
        var area = Read(content.Fields, AreaField);
        return IsValid(theme, slug, area) && content.Slug == StorageSlug(theme, slug!) ? (slug!, area!) : null;
    }

    /// <summary>保存前检查主题、别名和用途与内容存储键一致。</summary>
    public static bool HasValidIdentity(ContentDraft draft)
    {
        var theme = Read(draft.Fields, ThemeField);
        var slug = Read(draft.Fields, SlugField);
        var area = Read(draft.Fields, AreaField);
        return IsValid(theme, slug, area) && draft.Slug == StorageSlug(theme!, slug!);
    }

    private static bool IsValid(string? theme, string? slug, string? area) =>
        slug is { Length: > 0 and <= 100 } && NavigationOverlayTemplate.ResolveSlug(slug, theme) == slug &&
        area is "general" or "header" or "footer";

    private static string? Read(IReadOnlyDictionary<string, JsonElement> fields, string key) =>
        fields.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
