using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Sites;

namespace NetPress.Localization;

/// <summary>认证完成后，通过 ASP.NET Core 请求本地化中间件选择站点或用户语言。</summary>
internal sealed class LocalePipeline : IShellPipelineContributor
{
    public int Order => -900;

    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(app);
        var sourceCulture = CultureInfo.GetCultureInfo(context.HostServices.GetRequiredService<LocalizationOptions>().SourceLocale);
        var cultures = CultureInfo.GetCultures(CultureTypes.AllCultures).Append(sourceCulture).DistinctBy(static culture => culture.Name).ToArray();
        app.UseRequestLocalization(new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture(sourceCulture),
            SupportedCultures = cultures,
            SupportedUICultures = cultures,
            RequestCultureProviders =
            [
                new CustomRequestCultureProvider(http =>
                {
                    var options = http.RequestServices.GetRequiredService<LocalizationOptions>();
                    var siteLocale = http.RequestServices.GetService<ISiteInfo>()?.Current.Locale ?? options.SourceLocale;
                    var locale = http.RequestServices.GetService<IHooks>()?.Apply(LocalizationHooks.Locale, siteLocale,
                        new LocaleResolving(siteLocale, http.User, http.Request.Path.Value)) ?? siteLocale;
                    var culture = RequestLocale.CultureOf(locale);
                    return Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(culture.Name.Length == 0 ? options.SourceLocale : culture.Name));
                }),
            ],
        });
    }
}
