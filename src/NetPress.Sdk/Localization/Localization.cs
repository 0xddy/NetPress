using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.Localization;
using NetPress.Hooks;

namespace NetPress.Localization;

/// <summary>翻译资源的模块名称。</summary>
public static class TextDomains
{
    /// <summary>核心资源模块。</summary>
    public const string Core = "netpress";
}

/// <summary>浏览器端按模块组织的翻译资源。</summary>
public interface IClientTranslations
{
    /// <summary>当前语言、模块目录及复数规则的 JSON。</summary>
    string ToJson();
}

/// <summary>复数查询参数，数量只用于选形，模板占位符由调用方填充。</summary>
/// <param name="Count">数量。</param>
/// <param name="FallbackKey">复数回退键。</param>
public sealed record PluralTranslation(long Count, string FallbackKey);

/// <summary>官方本地化接口的上下文和复数扩展。</summary>
public static class LocalizerExtensions
{
    /// <summary>读取资源文本。</summary>
    public static string Translate(this IStringLocalizer localizer, string key) => localizer[key].Value;

    /// <summary>读取带上下文的资源文本。</summary>
    public static string TranslateContext(this IStringLocalizer localizer, string context, string key) => localizer[context + "\u0004" + key].Value;

    /// <summary>按数量读取复数模板。</summary>
    public static string TranslatePlural(this IStringLocalizer localizer, string key, string pluralKey, long count) => localizer[key, new PluralTranslation(count, pluralKey)].Value;

    /// <summary>按上下文和数量读取复数模板。</summary>
    public static string TranslatePluralContext(this IStringLocalizer localizer, string context, string key, string pluralKey, long count) => localizer.TranslatePlural(context + "\u0004" + key, context + "\u0004" + pluralKey, count);
}

/// <summary>资源声明与未接入语言服务时的中文资源。</summary>
public static class I18n
{
    /// <summary>声明稍后由本地化接口读取的资源键。</summary>
    public static string Mark(string key) => key;

    /// <summary>SDK 独立宿主使用的中文资源。</summary>
    public static IStringLocalizer Source { get; } = new SourceLocalizer();

    /// <summary>未接入语言包服务的独立宿主使用的资源工厂。</summary>
    public static IStringLocalizerFactory SourceFactory { get; } = new SourceLocalizerFactory();

    private sealed class SourceLocalizerFactory : IStringLocalizerFactory
    {
        public IStringLocalizer Create(Type resourceSource) => Source;
        public IStringLocalizer Create(string baseName, string location) => Source;
    }

    private sealed class SourceLocalizer : IStringLocalizer
    {
        public LocalizedString this[string name]
        {
            get
            {
                var found = SourceMessages.Values.TryGetValue(name, out var forms);
                return new LocalizedString(name, found ? forms![0] : name, !found);
            }
        }

        public LocalizedString this[string name, params object[] arguments]
        {
            get
            {
                if (arguments is [PluralTranslation plural])
                {
                    var found = SourceMessages.Values.TryGetValue(name, out var forms);
                    return new LocalizedString(name, found ? forms![plural.Count == 1 ? 0 : forms.Length - 1] : this[plural.Count == 1 ? name : plural.FallbackKey].Value, !found);
                }

                var value = this[name];
                return new LocalizedString(name, string.Format(CultureInfo.CurrentCulture, value.Value, arguments), value.ResourceNotFound);
            }
        }

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => SourceMessages.Values.Select(static item => new LocalizedString(item.Key, item.Value[0]));
    }
}

/// <summary>解析本次请求的界面语言时给钩子的信息。</summary>
/// <param name="SiteLocale">站点语言。</param>
/// <param name="User">当前用户；未登录为 <see langword="null"/>。</param>
/// <param name="Path">请求路径；作业里为 <see langword="null"/>。</param>
public sealed record LocaleResolving(string SiteLocale, ClaimsPrincipal? User, string? Path);

/// <summary>翻译钩子。</summary>
public static class LocalizationHooks
{
    /// <summary>决定本次请求的界面语言：值是语言代码（缺省站点语言），参数带站点语言、当前用户与请求路径；按用户或路径换语言的插件改它。相当于 WordPress 的 <c>determine_locale</c>。</summary>
    public static readonly FilterHook<string, LocaleResolving> Locale = new("localization.locale");
}
