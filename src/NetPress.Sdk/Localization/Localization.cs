using System.Security.Claims;
using NetPress.Hooks;

namespace NetPress.Localization;

/// <summary>文本域的名字。一个文本域对应一组翻译表（<c>{域}-{语言}.po</c>）。</summary>
public static class TextDomains
{
    /// <summary>核心：后台、核心模板、核心区块、内置模块与 REST 的文案。</summary>
    public const string Core = "netpress";
}

/// <summary>
/// 翻译器：把界面原文换成当前语言的译文，没有译文时原样返回。原文就是代码里写的简体中文（源语言），
/// 译文来自文本域的翻译表（PO 文件：核心随程序集附带，数据目录 <c>languages/</c> 与插件目录 <c>languages/</c> 里的覆盖它）。
/// 相当于 WordPress 的 <c>__()</c> / <c>_x()</c> / <c>_n()</c>。
/// </summary>
/// <remarks>
/// 后台与前台都按本次请求解析出的语言取译文（缺省是站点语言，<see cref="LocalizationHooks.Locale"/> 可改），作业里用站点语言。
/// 原文必须写成字面量：<c>netpress i18n extract</c> 靠扫源码提取，拼接或插值出来的字符串提取不到；
/// 带参数的句子用 <c>{0}</c> 占位、经索引器或 <see cref="string.Format(IFormatProvider, string, object?[])"/> 填。
/// 启动时登记、显示时才翻译的标签（内容类型名、菜单项）在登记处用 <see cref="I18n.Mark(string)"/> 标出来。
/// </remarks>
public interface ITranslator
{
    /// <summary>当前语言（BCP 47 代码，如 <c>en-US</c>）。</summary>
    string Locale { get; }

    /// <summary>文本域：核心是 <see cref="TextDomains.Core"/>，插件缺省等于插件 ID。</summary>
    string Domain { get; }

    /// <summary>译文；没有译文时原文。</summary>
    /// <param name="text">原文。</param>
    string this[string text] { get; }

    /// <summary>译文按当前区域性格式化（<see cref="string.Format(IFormatProvider, string, object?[])"/>）。</summary>
    /// <param name="text">原文，带 <c>{0}</c> 占位。</param>
    /// <param name="args">格式化参数。</param>
    string this[string text, params object?[] args] { get; }

    /// <summary>译文；没有译文时原文。相当于 WordPress 的 <c>__()</c>。</summary>
    /// <param name="text">原文。</param>
    string Translate(string text);

    /// <summary>带上下文的译文：同一原文在不同位置译法不同时用（如「发布」作动词与作状态）。没有译文时原文。相当于 WordPress 的 <c>_x()</c>。</summary>
    /// <param name="context">上下文，短词即可。</param>
    /// <param name="text">原文。</param>
    string TranslateContext(string context, string text);

    /// <summary>按数量选单复数形式的译文（选哪一形按翻译表的复数规则）；没有译文时数量为 1 返回单数原文、否则复数原文。返回值里的 <c>{0}</c> 由调用方格式化。相当于 WordPress 的 <c>_n()</c>。</summary>
    /// <param name="singular">单数原文。中文没有单复数，两个原文可以相同。</param>
    /// <param name="plural">复数原文。</param>
    /// <param name="count">数量。</param>
    string TranslatePlural(string singular, string plural, long count);

    /// <summary>带上下文的单复数译文。相当于 WordPress 的 <c>_nx()</c>。</summary>
    /// <param name="context">上下文。</param>
    /// <param name="singular">单数原文。</param>
    /// <param name="plural">复数原文。</param>
    /// <param name="count">数量。</param>
    string TranslatePluralContext(string context, string singular, string plural, long count);

    /// <summary>同一语言下另一个文本域的翻译器（插件翻译自己的文案时用，域名缺省是插件 ID）。</summary>
    /// <param name="domain">文本域。</param>
    ITranslator ForDomain(string domain);
}

/// <summary>给浏览器端脚本的翻译：当前语言下，翻译表里出处在 <c>client/</c> 目录的原文到译文。后台页面把它写进 <c>&lt;script type="application/json" id="np-i18n"&gt;</c>，编辑器与组件脚本的 <c>__()</c> 从那里读。</summary>
public interface IClientTranslations
{
    /// <summary>JSON：<c>{"locale":"en-US","messages":{"原文":"译文"}}</c>，复数条目另在 <c>plurals</c> 中带 <c>forms</c> 数组与 <c>rule</c> 表达式；源语言时 <c>messages</c> 是空对象。文本已把 <c>&lt;/</c> 断开，可直接写进 <c>&lt;script&gt;</c>。</summary>
    string ToJson();
}

/// <summary>翻译相关的标记函数。</summary>
public static class I18n
{
    /// <summary>
    /// 把原文标成「要翻译」但此刻不翻译、原样返回：内容类型名、分类法名、后台菜单项、设置项标签这些在 Shell 启动时登记、
    /// 显示时才按当时的语言翻译（<c>T[definition.Label]</c>）的字符串用它，<c>netpress i18n extract</c> 才提取得到。相当于 WordPress 的 <c>noop</c> 系函数。
    /// </summary>
    /// <param name="text">原文。</param>
    /// <returns>原文本身。</returns>
    public static string Mark(string text) => text;

    /// <summary>源语言翻译器：原样返回原文（格式化用固定区域性）。没接翻译子系统的宿主与测试用它顶替 <see cref="ITranslator"/>。</summary>
    public static ITranslator Source { get; } = new SourceTranslator();

    private sealed class SourceTranslator : ITranslator
    {
        public string Locale => "zh-CN";

        public string Domain => TextDomains.Core;

        public string this[string text] => text;

        public string this[string text, params object?[] args] => args.Length == 0 ? text : string.Format(System.Globalization.CultureInfo.InvariantCulture, text, args);

        public string Translate(string text) => text;

        public string TranslateContext(string context, string text) => text;

        public string TranslatePlural(string singular, string plural, long count) => count == 1 ? singular : plural;

        public string TranslatePluralContext(string context, string singular, string plural, long count) => count == 1 ? singular : plural;

        public ITranslator ForDomain(string domain) => this;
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
