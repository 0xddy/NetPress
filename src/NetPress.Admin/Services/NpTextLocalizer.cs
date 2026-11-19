using Microsoft.Extensions.Localization;
using NetPress.Localization;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>把组件库的文案出口 <see cref="NpText"/> 接到翻译器：键先换成组件库自带的中文（源语言原文），再按当前语言查译文。</summary>
internal sealed class NpTextLocalizer(IStringLocalizer translator) : IStringLocalizer<NpText>
{
    /// <inheritdoc />
    public LocalizedString this[string name]
    {
        get
        {
            var source = NpText.ResourceKey(name);
            var translated = translator.Translate(source);
            return new LocalizedString(name, translated, resourceNotFound: false);
        }
    }

    /// <inheritdoc />
    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            var source = NpText.ResourceKey(name);
            var translated = translator[source, arguments];
            return new LocalizedString(name, translated, resourceNotFound: false);
        }
    }

    /// <inheritdoc />
    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => translator.GetAllStrings(includeParentCultures);
}
