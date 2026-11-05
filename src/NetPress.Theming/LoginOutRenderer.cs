using System.Globalization;
using Fluid;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>区块与主题共用账号端点、防伪与可覆盖的登录片段，不重复实现认证。</summary>
internal sealed class LoginOutRenderer : ILoginOutRenderer
{
    private readonly ThemeRuntime _theme;
    private readonly IHttpContextAccessor _http;
    private readonly IFormRegistry _forms;
    private readonly IFluidTemplate _template;
    private int _sequence;

    public LoginOutRenderer(ThemeRuntime theme, IHttpContextAccessor http, IFormRegistry forms)
    {
        _theme = theme;
        _http = http;
        _forms = forms;
        if (!theme.Options.Parser.TryParse("{% render 'parts/loginout' %}", out _template!, out var error))
            throw new InvalidOperationException(error);
    }

    public async ValueTask<Html> RenderAsync(bool displayLoginAsForm, bool redirectToCurrent, BlockWrapperAttributes wrapper, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wrapper);
        cancellationToken.ThrowIfCancellationRequested();
        if (_http.HttpContext is not { } http)
            return Html.Empty;
        var authenticated = http.User.Identities.Any(static identity => identity.IsAuthenticated);
        var name = authenticated ? "logout" : "login";
        if (_forms.Find(name) is not { } form)
            return Html.Empty;
        var current = http.Request.PathBase.Add(http.Request.Path).Value + http.Request.QueryString.Value;
        if (string.IsNullOrEmpty(current) || !current.StartsWith('/') || current.StartsWith("//", StringComparison.Ordinal))
            current = "/";
        var inlineForm = !authenticated && displayLoginAsForm;
        var returnUrl = redirectToCurrent || inlineForm ? current : "/";
        var token = authenticated || inlineForm ? http.RequestServices.GetService<IAntiforgery>()?.GetAndStoreTokens(http) : null;
        // 身份分支与防伪令牌仅供当前访客使用，不进入页面或片段共享缓存。
        http.Response.Headers.CacheControl = "no-store";
        var model = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["authenticated"] = authenticated,
            ["inline_form"] = inlineForm,
            ["action"] = form.Action,
            ["method"] = form.Method,
            ["return_url"] = returnUrl,
            ["login_url"] = form.Action + (redirectToCurrent ? (form.Action.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "returnUrl=" + Uri.EscapeDataString(current) : string.Empty),
            ["field_prefix"] = "np-loginout-" + (++_sequence).ToString(CultureInfo.InvariantCulture),
        };
        var context = new TemplateContext(_theme.Options.TemplateOptions) { AllowModelMembers = false };
        context.SetValue("loginout", model);
        context.SetValue("csrf_field", token is null ? Html.Empty : new Html("<input type=\"hidden\" name=\"" + Html.Escape(token.FormFieldName) + "\" value=\"" + Html.Escape(token.RequestToken) + "\">"));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        await _template.RenderAsync(writer, ThemeRuntime.Encoder, context).ConfigureAwait(false);
        var classes = "np-block-loginout " + (authenticated ? "logged-in" : "logged-out") + (inlineForm ? " has-login-form" : string.Empty);
        return new Html("<div" + wrapper.ToAttributes(classes) + ">" + writer.ToString() + "</div>\n");
    }
}
