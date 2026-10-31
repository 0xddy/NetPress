using System.Globalization;
using NetPress.Localization.Po;
using NetPress.Sites;

namespace NetPress.Localization;

/// <summary>
/// 翻译器实现：语言取本次请求解析出的（<see cref="RequestLocale"/>），没有就是站点语言；等于源语言时不查表。
/// 核心文本域找不到译文时再查各插件的表（插件登记的内容类型名、菜单项在后台显示时经核心翻译器翻译，这样也能译到）。
/// </summary>
internal sealed class Translator : ITranslator
{
    private readonly TranslationCatalogs _catalogs;
    private readonly ISiteInfo? _site;
    private readonly LocalizationOptions _options;

    /// <summary>创建核心文本域的翻译器。</summary>
    /// <param name="catalogs">翻译表仓库。</param>
    /// <param name="site">站点信息；没有（没接数据层的 Shell）时语言落到源语言。</param>
    /// <param name="options">配置。</param>
    public Translator(TranslationCatalogs catalogs, ISiteInfo? site, LocalizationOptions options)
        : this(catalogs, site, options, TextDomains.Core)
    {
    }

    private Translator(TranslationCatalogs catalogs, ISiteInfo? site, LocalizationOptions options, string domain)
    {
        _catalogs = catalogs;
        _site = site;
        _options = options;
        Domain = domain;
    }

    /// <inheritdoc />
    public string Locale
    {
        get
        {
            var ambient = RequestLocale.Current;
            if (!string.IsNullOrWhiteSpace(ambient))
            {
                return ambient;
            }

            var site = _site?.Current.Locale;
            return string.IsNullOrWhiteSpace(site) ? _options.SourceLocale : site;
        }
    }

    /// <inheritdoc />
    public string Domain { get; }

    /// <inheritdoc />
    public string this[string text] => Translate(text);

    /// <inheritdoc />
    public string this[string text, params object?[] args] => Format(Translate(text), args);

    /// <inheritdoc />
    public string Translate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Lookup(null, text, null, 1) ?? text;
    }

    /// <inheritdoc />
    public string TranslateContext(string context, string text)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(text);
        return Lookup(context, text, null, 1) ?? text;
    }

    /// <inheritdoc />
    public string TranslatePlural(string singular, string plural, long count)
    {
        ArgumentNullException.ThrowIfNull(singular);
        ArgumentNullException.ThrowIfNull(plural);
        return Lookup(null, singular, plural, count) ?? (count == 1 ? singular : plural);
    }

    /// <inheritdoc />
    public string TranslatePluralContext(string context, string singular, string plural, long count)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(singular);
        ArgumentNullException.ThrowIfNull(plural);
        return Lookup(context, singular, plural, count) ?? (count == 1 ? singular : plural);
    }

    /// <inheritdoc />
    public ITranslator ForDomain(string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        return string.Equals(domain, Domain, StringComparison.Ordinal) ? this : new Translator(_catalogs, _site, _options, domain);
    }

    /// <summary>当前语言的区域性（格式化数字与日期用）。</summary>
    public CultureInfo Culture => RequestLocale.CultureOf(Locale);

    private string Format(string template, object?[] args) => args.Length == 0 ? template : string.Format(Culture, template, args);

    private bool IsSource(string locale) =>
        string.Equals(locale, _options.SourceLocale, StringComparison.OrdinalIgnoreCase)
        || string.Equals(locale, RequestLocale.LanguageOf(_options.SourceLocale), StringComparison.OrdinalIgnoreCase);

    private string? Lookup(string? context, string id, string? pluralId, long count)
    {
        var locale = Locale;
        if (IsSource(locale))
        {
            return null;
        }

        if (Find(_catalogs.Get(Domain, locale), context, id, pluralId, count) is { } own)
        {
            return own;
        }

        if (!string.Equals(Domain, TextDomains.Core, StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var domain in _catalogs.Domains)
        {
            if (string.Equals(domain, TextDomains.Core, StringComparison.Ordinal))
            {
                continue;
            }

            if (Find(_catalogs.Get(domain, locale), context, id, pluralId, count) is { } other)
            {
                return other;
            }
        }

        return null;
    }

    private static string? Find(IReadOnlyList<PoCatalog> layers, string? context, string id, string? pluralId, long count)
    {
        foreach (var layer in layers)
        {
            if (!layer.TryGet(context, id, out var entry) || !entry.IsTranslated)
            {
                continue;
            }

            if (pluralId is null)
            {
                return entry.Translations[0];
            }

            var index = layer.Plural.IndexOf(count);
            if (index < entry.Translations.Count && entry.Translations[index].Length > 0)
            {
                return entry.Translations[index];
            }

            return entry.Translations[0];
        }

        return null;
    }
}
