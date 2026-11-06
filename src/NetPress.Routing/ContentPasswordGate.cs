using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;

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

    /// <summary>创建。</summary>
    /// <param name="http">请求访问器。</param>
    /// <param name="dataProtection">数据保护。</param>
    /// <param name="time">时钟。</param>
    public ContentPasswordGate(IHttpContextAccessor http, IDataProtectionProvider dataProtection, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(dataProtection);
        ArgumentNullException.ThrowIfNull(time);
        _http = http;
        _protector = dataProtection.CreateProtector(Purpose);
        _time = time;
    }

    /// <inheritdoc />
    public bool IsLocked(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content.Password is not null && !Matches(content, Remembered());
    }

    /// <inheritdoc />
    public bool Matches(Content content, string? password)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content.Password is not null && password is not null && string.Equals(content.Password, password.Trim(), StringComparison.Ordinal);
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
        var id = content.Id.ToString(CultureInfo.InvariantCulture);
        var returnUrl = http is null ? "/" : http.Request.Path.Value + http.Request.QueryString.Value;
        var csrf = "";
        if (http?.RequestServices.GetService<IAntiforgery>() is { } antiforgery)
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            csrf = $"<input type=\"hidden\" name=\"{tokens.FormFieldName}\" value=\"{WebUtility.HtmlEncode(tokens.RequestToken ?? "")}\">";
        }

        // 照 WordPress get_the_password_form() 的结构（class、label、按钮文字），字段名换成 NetPress 的
        return new Html(
            $"<form class=\"post-password-form\" method=\"post\" action=\"{ContentPassword.FormAction}\">" +
            $"<p>{ContentPassword.ProtectedExcerpt}</p>" +
            $"<p><label for=\"pwbox-{id}\">密码： <input name=\"password\" id=\"pwbox-{id}\" type=\"password\" spellcheck=\"false\" size=\"20\" autocomplete=\"current-password\" required></label> " +
            "<input type=\"submit\" name=\"submit\" value=\"提交\"></p>" +
            csrf +
            $"<input type=\"hidden\" name=\"returnUrl\" value=\"{WebUtility.HtmlEncode(returnUrl)}\">" +
            "</form>");
    }

    private string? Remembered()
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
