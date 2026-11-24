using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Localization.Po;
using NetPress.Sites;
using OrchardCore.Localization;
using OrchardCore.Localization.PortableObject;

namespace NetPress.Localization;

/// <summary>将站点语言包的覆盖顺序接入 Orchard Core 的 PO 本地化实现。</summary>
internal sealed class PoStringLocalizer(TranslationCatalogs catalogs, ISiteInfo? site, LocalizationOptions options, string domain, IHttpContextAccessor? http = null) : IStringLocalizer
{
    internal string Locale => http?.HttpContext?.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture.Name ?? site?.Current.Locale ?? RequestLocale.Current ?? options.SourceLocale;

    public LocalizedString this[string name] => Read(name, null);

    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            if (arguments is [PluralTranslation plural])
            {
                return Read(name, plural);
            }

            var value = Read(name, null);
            try
            {
                return new LocalizedString(name, string.Format(CultureInfo.CurrentCulture, value.Value, arguments), value.ResourceNotFound);
            }
            catch (FormatException)
            {
                return value;
            }
        }
    }

    private LocalizedString Read(string name, PluralTranslation? plural)
    {
        ArgumentNullException.ThrowIfNull(name);
        var separator = name.IndexOf('\u0004');
        var context = separator < 0 ? null : name[..separator];
        var key = separator < 0 ? name : name[(separator + 1)..];
        foreach (var catalog in Layers(true))
        {
            var localizer = catalog.Localizer(context);
            if (plural is null)
            {
                var value = localizer[key];
                if (!value.ResourceNotFound)
                {
                    return new LocalizedString(name, value.Value);
                }
            }
            else if (catalog.TryGet(context, key, out var entry) && entry.IsTranslated)
            {
                // Orchard 的公开数量类型为 int，语言包目录仍接受完整的 long 数量。
                if (plural.Count is >= int.MinValue and <= int.MaxValue)
                {
                    var (value, _) = localizer.GetTranslation(key, new PluralizationArgument
                    {
                        Count = (int)plural.Count,
                        Forms = [I18n.Source[name].Value],
                        Arguments = [],
                    });
                    return new LocalizedString(name, value.Value);
                }

                var index = catalog.Plural.IndexOf(plural.Count);
                return new LocalizedString(name, entry.Translations[Math.Min(index, entry.Translations.Count - 1)]);
            }
        }

        if (domain == TextDomains.Core)
        {
            return plural is null ? I18n.Source[name] : I18n.Source[name, plural];
        }

        var fallback = plural is not null && plural.Count != 1 ? plural.FallbackKey : name;
        var fallbackSeparator = fallback.IndexOf('\u0004');
        return new LocalizedString(name, fallbackSeparator < 0 ? fallback : fallback[(fallbackSeparator + 1)..], resourceNotFound: true);
    }

    private IEnumerable<PoCatalog> Layers(bool includeParentCultures)
    {
        var current = catalogs.Get(domain, Locale, includeParentCultures);
        return includeParentCultures && !string.Equals(Locale, options.SourceLocale, StringComparison.OrdinalIgnoreCase)
            ? current.Concat(catalogs.Get(domain, options.SourceLocale))
            : current;
    }

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Layers(includeParentCultures).SelectMany(static catalog => catalog.Entries).Where(static entry => entry.IsTranslated))
        {
            if (seen.Add(entry.Key))
            {
                yield return new LocalizedString(entry.Key, entry.Translations[0]);
            }
        }

        if (includeParentCultures && domain == TextDomains.Core)
        {
            foreach (var value in I18n.Source.GetAllStrings(true))
            {
                if (seen.Add(value.Name))
                {
                    yield return value;
                }
            }
        }
    }
}

/// <summary>每个 PO 层的 Orchard 目录，随语言包缓存一起更新。</summary>
internal sealed class OrchardCatalog : ILocalizationManager
{
    private readonly CultureDictionary _dictionary;
    private readonly ConcurrentDictionary<string, PortableObjectStringLocalizer> _localizers = new(StringComparer.Ordinal);

    public OrchardCatalog(PoCatalog catalog)
    {
        _dictionary = new CultureDictionary(string.Empty, n => catalog.Plural.IndexOf(n));
        _dictionary.MergeTranslations(catalog.Entries.Where(static entry => entry.IsTranslated)
            .Select(static entry => new CultureDictionaryRecord(entry.Id, entry.Context, entry.Translations.ToArray())));
    }

    public CultureDictionary GetDictionary(CultureInfo culture) => _dictionary;

    public PortableObjectStringLocalizer Localizer(string? context) => _localizers.GetOrAdd(context ?? string.Empty,
        value => new PortableObjectStringLocalizer(value.Length == 0 ? null : value, this, false, NullLogger.Instance));
}

/// <summary>按资源模块创建官方本地化接口。</summary>
internal sealed class PoLocalizerFactory(TranslationCatalogs catalogs, ISiteInfo? site, LocalizationOptions options, IReadOnlySet<string>? coreModules = null, IHttpContextAccessor? http = null, IReadOnlyDictionary<System.Reflection.Assembly, string>? resourceDomains = null) : IStringLocalizerFactory
{
    public IStringLocalizer Create(Type resourceSource)
    {
        ArgumentNullException.ThrowIfNull(resourceSource);
        if (resourceDomains?.TryGetValue(resourceSource.Assembly, out var domain) == true)
        {
            return Create(domain, string.Empty);
        }

        var assembly = resourceSource.Assembly.GetName().Name!;
        return Create(assembly.StartsWith("NetPress.", StringComparison.Ordinal) ? TextDomains.Core : assembly, string.Empty);
    }

    public IStringLocalizer Create(string baseName, string location) => new PoStringLocalizer(catalogs, site, options,
        string.IsNullOrEmpty(baseName) || coreModules?.Contains(baseName) == true ? TextDomains.Core : baseName, http);
}
