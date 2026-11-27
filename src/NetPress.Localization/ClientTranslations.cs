using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Localization;
using NetPress.Localization.Po;

namespace NetPress.Localization;

/// <summary>从同一组 PO 语言包输出按模块隔离的浏览器资源。</summary>
internal sealed class ClientTranslations(TranslationCatalogs catalogs, IStringLocalizer localizer, LocalizationOptions options) : IClientTranslations
{
    private readonly ConcurrentDictionary<string, (int Version, string Json)> _cache = new(StringComparer.Ordinal);

    public string ToJson()
    {
        var locale = (localizer as PoStringLocalizer)?.Locale ?? RequestLocale.Current ?? options.SourceLocale;
        var version = catalogs.Version;
        if (_cache.TryGetValue(locale, out var cached) && cached.Version == version)
        {
            return cached.Json;
        }

        var domains = catalogs.Domains.Order(StringComparer.Ordinal).ToDictionary(
            static domain => domain,
            domain => string.Equals(locale, options.SourceLocale, StringComparison.OrdinalIgnoreCase)
                ? catalogs.Get(domain, locale)
                : (IReadOnlyList<PoCatalog>)[.. catalogs.Get(domain, locale), .. catalogs.Get(domain, options.SourceLocale)],
            StringComparer.Ordinal);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("locale", locale);
            writer.WritePropertyName("domains");
            writer.WriteStartObject();
            foreach (var (domain, layers) in domains)
            {
                writer.WritePropertyName(domain);
                WriteDomain(writer, layers);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        var json = Encoding.UTF8.GetString(buffer.ToArray());
        if (catalogs.Version == version)
        {
            _cache[locale] = (version, json);
        }

        return json;
    }

    private static void WriteDomain(Utf8JsonWriter writer, IReadOnlyList<PoCatalog> layers)
    {
        var clientKeys = layers.SelectMany(static layer => layer.Entries).Where(IsClient).Select(static entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var messages = new Dictionary<string, (PoEntry Entry, PluralRule Rule)>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            foreach (var entry in layer.Entries.Where(entry => entry.IsTranslated && clientKeys.Contains(entry.Key)))
            {
                messages.TryAdd(entry.Key, (entry, layer.Plural));
            }
        }

        writer.WriteStartObject();
        writer.WritePropertyName("messages");
        writer.WriteStartObject();
        foreach (var (key, value) in messages.Where(static item => item.Value.Entry.PluralId is null).OrderBy(static item => item.Key, StringComparer.Ordinal))
        {
            writer.WriteString(key, value.Entry.Translations[0]);
        }

        writer.WriteEndObject();
        writer.WritePropertyName("plurals");
        writer.WriteStartObject();
        foreach (var (key, value) in messages.Where(static item => item.Value.Entry.PluralId is not null).OrderBy(static item => item.Key, StringComparer.Ordinal))
        {
            writer.WritePropertyName(key);
            writer.WriteStartObject();
            writer.WriteString("rule", value.Rule.Expression);
            writer.WritePropertyName("forms");
            writer.WriteStartArray();
            foreach (var form in value.Entry.Translations)
            {
                writer.WriteStringValue(form);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static bool IsClient(PoEntry entry) => entry.References.Any(static reference =>
    {
        var separator = reference.LastIndexOf(':');
        var path = separator < 0 ? reference : reference[..separator];
        return path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase);
    });
}
