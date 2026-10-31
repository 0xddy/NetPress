using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using NetPress.Localization.Po;

namespace NetPress.Localization;

/// <summary>给浏览器端脚本的翻译：当前语言下，核心与各插件翻译表里出处在 <c>client/</c> 的单数条目，按语言缓存（翻译表重新加载就重算）。</summary>
internal sealed class ClientTranslations : IClientTranslations
{
    private readonly TranslationCatalogs _catalogs;
    private readonly ITranslator _translator;
    private readonly ConcurrentDictionary<string, (int Version, string Json)> _json = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>创建。</summary>
    /// <param name="catalogs">翻译表仓库。</param>
    /// <param name="translator">核心翻译器（取当前语言）。</param>
    public ClientTranslations(TranslationCatalogs catalogs, ITranslator translator)
    {
        _catalogs = catalogs;
        _translator = translator;
    }

    /// <inheritdoc />
    public string ToJson()
    {
        var locale = _translator.Locale;
        var version = _catalogs.Version;
        if (_json.TryGetValue(locale, out var cached) && cached.Version == version)
        {
            return cached.Json;
        }

        var json = Write(locale, Collect(locale));
        _json[locale] = (_catalogs.Version, json);
        return json;
    }

    private Dictionary<string, string> Collect(string locale)
    {
        var messages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var domain in _catalogs.Domains)
        {
            foreach (var layer in _catalogs.Get(domain, locale))
            {
                foreach (var entry in layer.Entries)
                {
                    if (!entry.IsTranslated || entry.PluralId is not null || !IsClient(entry))
                    {
                        continue;
                    }

                    messages.TryAdd(entry.Key, entry.Translations[0]);
                }
            }
        }

        return messages;
    }

    private static bool IsClient(PoEntry entry)
    {
        foreach (var reference in entry.References)
        {
            if (reference.StartsWith("client/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string Write(string locale, Dictionary<string, string> messages)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("locale", locale);
            writer.WritePropertyName("messages");
            writer.WriteStartObject();
            foreach (var (key, value) in messages.OrderBy(static m => m.Key, StringComparer.Ordinal))
            {
                writer.WriteString(key, value);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        // 写进 <script> 里：把 </ 断开，免得提前结束脚本
        return Encoding.UTF8.GetString(buffer.ToArray()).Replace("</", "<\\/", StringComparison.Ordinal);
    }
}
