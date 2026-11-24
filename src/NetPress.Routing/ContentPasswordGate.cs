using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Localization;

namespace NetPress.Routing;

/// <summary>
/// <see cref="IContentPasswordGate"/>：cookie <c>np_postpass</c> 里存数据保护过的密码（同 WordPress 的 <c>wp-postpass_</c>：一份 cookie、谁的密码对得上就能看谁），十天有效。
/// </summary>
public sealed class ContentPasswordGate : IContentPasswordGate
{
    private const string Purpose = "NetPress.ContentPassword";

    private readonly IHttpContextAccessor _http;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _time;
    private readonly IStringLocalizer _translator;

    /// <summary>创建。</summary>
    /// <param name="http">请求访问器。</param>
    /// <param name="dataProtection">数据保护。</param>
    /// <param name="time">时钟。</param>
    /// <param name="translator">站点翻译。</param>
    public ContentPasswordGate(IHttpContextAccessor http, IDataProtectionProvider dataProtection, TimeProvider time, IStringLocalizer? translator = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(dataProtection);
        ArgumentNullException.ThrowIfNull(time);
        _http = http;
        _protector = dataProtection.CreateProtector(Purpose);
        _time = time;
        _translator = translator ?? I18n.Source;
    }

    /// <inheritdoc />
    public bool IsLocked(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content.Password is not null && !Matches(content, RememberedPassword());
    }

    /// <inheritdoc />
    public bool Matches(Content content, string? password)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Password is null || password is null)
            return false;

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(content.Password));
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(password.Trim()));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    /// <inheritdoc />
    public void Unlock(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (_http.HttpContext is not { } http)
        {
            return;
        }

        http.Response.Cookies.Append(ContentPassword.CookieName, _protector.Protect(password.Trim()), new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = _time.GetUtcNow().Add(ContentPassword.CookieLifetime),
        });
    }

    /// <inheritdoc />
    public Html PasswordForm(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var http = _http.HttpContext;
        var id = "pwbox-" + content.Id.ToString(CultureInfo.InvariantCulture);
        var returnUrl = http is null ? "/" : http.Request.Path.Value + http.Request.QueryString.Value;
        var prompt = _translator["PostPassword.Prompt"].Value;
        var label = _translator["PostPassword.Label"].Value;
        var submit = _translator["PostPassword.Enter"].Value;
        var csrf = "";
        if (http?.RequestServices.GetService<IAntiforgery>() is { } antiforgery)
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            csrf = $"<input type=\"hidden\" name=\"{tokens.FormFieldName}\" value=\"{WebUtility.HtmlEncode(tokens.RequestToken ?? "")}\">";
        }

        var attempted = RememberedPassword();
        var incorrect = attempted is not null && !Matches(content, attempted) && SamePageReferrer(http?.Request);
        var errorId = "error-" + id;
        var error = incorrect
            ? $"<div class=\"post-password-form-invalid-password\" role=\"alert\"><p id=\"{errorId}\">{WebUtility.HtmlEncode(_translator["PostPassword.Invalid"].Value)}</p></div>"
            : "";
        var describedBy = incorrect ? $" aria-invalid=\"true\" aria-describedby=\"{errorId}\"" : "";
        var errorClass = incorrect ? " password-form-error" : "";
        return new Html(
            $"<form class=\"post-password-form{errorClass}\" method=\"post\" action=\"{ContentPassword.FormAction}\">" +
            error +
            $"<p>{WebUtility.HtmlEncode(prompt)}</p>" +
            $"<p><label for=\"{id}\">{WebUtility.HtmlEncode(label)} <input name=\"password\" id=\"{id}\" type=\"password\" spellcheck=\"false\" size=\"20\" autocomplete=\"current-password\" required{describedBy}></label> " +
            $"<span class=\"wp-block-button\"><input type=\"submit\" name=\"submit\" class=\"wp-block-button__link wp-element-button\" value=\"{WebUtility.HtmlEncode(submit)}\"></span></p>" +
            csrf +
            $"<input type=\"hidden\" name=\"returnUrl\" value=\"{WebUtility.HtmlEncode(returnUrl)}\">" +
            "</form>");
    }

    // 同一页面返回且浏览器已有有效的密码 cookie 时才显示错误。
    private static bool SamePageReferrer(HttpRequest? request) =>
        request is not null &&
        Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referrer) &&
        Uri.TryCreate(request.GetEncodedUrl(), UriKind.Absolute, out var current) &&
        Uri.Compare(referrer, current, UriComponents.HttpRequestUrl, UriFormat.UriEscaped, StringComparison.Ordinal) == 0;

    /// <inheritdoc />
    public string? RememberedPassword()
    {
        if (_http.HttpContext is not { } http || !http.Request.Cookies.TryGetValue(ContentPassword.CookieName, out var cookie) || string.IsNullOrEmpty(cookie))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(cookie);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;   // 密钥换了或 cookie 被改过：当没输过
        }
    }
}
