using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using NetPress.Localization.Po;

namespace NetPress.Localization;

/// <summary>给浏览器端脚本的翻译：核心与插件翻译表里的 TypeScript 条目，按语言缓存，复数保留所属翻译表的选形规则。</summary>
internal sealed class ClientTranslations : IClientTranslations
{
    private readonly TranslationCatalogs _catalogs;
    private readonly ITranslator _translator;
    private readonly LocalizationOptions _options;
    private readonly ConcurrentDictionary<string, (int Version, string Json)> _json = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>创建。</summary>
    /// <param name="catalogs">翻译表仓库。</param>
    /// <param name="translator">核心翻译器（取当前语言）。</param>
    /// <param name="options">源语言配置。</param>
    public ClientTranslations(TranslationCatalogs catalogs, ITranslator translator, LocalizationOptions options)
    {
        _catalogs = catalogs;
        _translator = translator;
        _options = options;
    }

    /// <inheritdoc />
    public string ToJson()
    {
        var locale = _translator.Locale;
        // 先触发文件重查，再比较版本；只有客户端取译文时也能读到站点覆盖文件的改动。
        var source = string.Equals(locale, _options.SourceLocale, StringComparison.OrdinalIgnoreCase)
            || string.Equals(locale, RequestLocale.LanguageOf(_options.SourceLocale), StringComparison.OrdinalIgnoreCase);
        var layers = source ? [] : _catalogs.Domains.SelectMany(domain => _catalogs.Get(domain, locale)).ToArray();
        var version = _catalogs.Version;
        if (_json.TryGetValue(locale, out var cached) && cached.Version == version)
        {
            return cached.Json;
        }

        var json = Write(locale, Collect(layers));
        _json[locale] = (version, json);
        return json;
    }

    private static Dictionary<string, (PoEntry Entry, PluralRule Rule)> Collect(IReadOnlyList<PoCatalog> layers)
    {
        var messages = new Dictionary<string, (PoEntry Entry, PluralRule Rule)>(StringComparer.Ordinal);
        var keys = layers.SelectMany(static layer => layer.Entries).Where(IsClient).Select(static entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            foreach (var entry in layer.Entries)
            {
                if (!entry.IsTranslated || !keys.Contains(entry.Key))
                {
                    continue;
                }

                messages.TryAdd(entry.Key, (entry, layer.Plural));
            }
        }

        return messages;
    }

    private static bool IsClient(PoEntry entry)
    {
        foreach (var reference in entry.References)
        {
            var separator = reference.LastIndexOf(':');
            var path = separator < 0 ? reference : reference[..separator];
            if (path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string Write(string locale, Dictionary<string, (PoEntry Entry, PluralRule Rule)> messages)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("locale", locale);
            writer.WritePropertyName("messages");
            writer.WriteStartObject();
            foreach (var (key, value) in messages.Where(static m => m.Value.Entry.PluralId is null).OrderBy(static m => m.Key, StringComparer.Ordinal))
            {
                writer.WriteString(key, value.Entry.Translations[0]);
            }

            writer.WriteEndObject();
            if (messages.Values.Any(static value => value.Entry.PluralId is not null))
            {
                writer.WritePropertyName("plurals");
                writer.WriteStartObject();
                foreach (var (key, value) in messages.Where(static m => m.Value.Entry.PluralId is not null).OrderBy(static m => m.Key, StringComparer.Ordinal))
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
            }

            writer.WriteEndObject();
        }

        // 写进 <script> 里：把 </ 断开，免得提前结束脚本
        return Encoding.UTF8.GetString(buffer.ToArray()).Replace("</", "<\\/", StringComparison.Ordinal);
    }
}
