using System.Globalization;

namespace NetPress.Localization;

/// <summary>本次请求解析出的界面语言（环境值，随异步流传播）：语言中间件设，翻译器读；没设时翻译器用站点语言。</summary>
internal static class RequestLocale
{
    /// <summary>当前环境里的语言；没设为 <see langword="null"/>。</summary>
    public static string? Current => CultureInfo.CurrentUICulture.Name.Length == 0 ? null : CultureInfo.CurrentUICulture.Name;

    /// <summary>设环境里的语言（<see langword="null"/> 清掉）。</summary>
    /// <param name="locale">语言代码。</param>
    public static void Set(string? locale)
    {
        var culture = locale is null ? CultureInfo.InvariantCulture : CultureOf(locale);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>把语言代码换成区域性；不认识的代码给固定区域性。</summary>
    /// <param name="locale">语言代码。</param>
    public static CultureInfo CultureOf(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return CultureInfo.InvariantCulture;
        }

        try
        {
            return CultureInfo.GetCultureInfo(locale);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    /// <summary>语言代码的语言部分（<c>en-US</c> → <c>en</c>）；没有连字符就是原样。</summary>
    /// <param name="locale">语言代码。</param>
    public static string LanguageOf(string locale)
    {
        var dash = locale.IndexOfAny(['-', '_']);
        return dash > 0 ? locale[..dash] : locale;
    }
}
