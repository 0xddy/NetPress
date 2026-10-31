using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Sites;

namespace NetPress.Localization;

/// <summary>
/// 语言中间件：认证之后、其余中间件之前，决定本次请求的界面语言（站点语言，经 <see cref="LocalizationHooks.Locale"/> 过滤），
/// 记进环境值供翻译器读，并把线程的区域性设成它（数字与日期的格式跟着走）。
/// </summary>
internal sealed class LocalePipeline : IShellPipelineContributor
{
    /// <summary>排在认证（-1000）之后。</summary>
    public int Order => -900;

    /// <inheritdoc />
    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Use(static async (http, next) =>
        {
            var siteLocale = http.RequestServices.GetService<ISiteInfo>()?.Current.Locale;
            if (string.IsNullOrWhiteSpace(siteLocale))
            {
                siteLocale = http.RequestServices.GetRequiredService<LocalizationOptions>().SourceLocale;
            }

            var locale = siteLocale;
            if (http.RequestServices.GetService<IHooks>() is { } hooks)
            {
                locale = hooks.Apply(LocalizationHooks.Locale, siteLocale, new LocaleResolving(siteLocale, http.User, http.Request.Path.Value));
                if (string.IsNullOrWhiteSpace(locale))
                {
                    locale = siteLocale;
                }
            }

            RequestLocale.Set(locale);
            var culture = RequestLocale.CultureOf(locale);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            try
            {
                await next(http);
            }
            finally
            {
                RequestLocale.Set(null);
            }
        });
    }
}
