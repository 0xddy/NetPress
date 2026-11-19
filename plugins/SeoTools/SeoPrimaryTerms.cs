using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;

namespace NetPress.Plugins.SeoTools;

/// <summary>为已关联的层级术语保留每个分类法的首选值。</summary>
internal static class SeoPrimaryTerms
{
    private const string Prefix = "seo_primary_";

    public static Dictionary<string, string> FieldsFor(ContentTypeDefinition type, ITaxonomyRegistry taxonomies) =>
        taxonomies.All.Where(taxonomy => taxonomy.Hierarchical && taxonomy.ShowInAdmin && taxonomy.AppliesTo(type))
            .ToDictionary(static taxonomy => taxonomy.Name, static taxonomy => Prefix + taxonomy.Name, StringComparer.Ordinal);

    public static long Choose(Content content, string taxonomy, long fallback)
    {
        var key = Prefix + taxonomy;
        return content.Fields.TryGetValue(key, out var field) && field.ValueKind == JsonValueKind.Number
            && field.TryGetInt64(out var selected) && content.Terms.TryGetValue(taxonomy, out var assigned) && assigned.Contains(selected)
            ? selected : fallback;
    }

    public static ValueTask<ContentDraft> NormalizeAsync(ContentDraft draft, ContentRef _, HookContext context)
    {
        if (!draft.Fields.Keys.Any(static name => name.StartsWith(Prefix, StringComparison.Ordinal)))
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
