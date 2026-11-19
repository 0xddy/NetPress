using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace NetPress.Api.Endpoints;

/// <summary>前台把邮件里的重置凭据换成与表单绑定的临时、带保护的浏览器状态。</summary>
internal sealed record PasswordResetGrant(long UserId, string Token, string FormId)
{
    private const string Cookie = "np_password_reset";
    private const string Purpose = "NetPress.AccountPasswordReset.v1";

    internal static bool TryUserId(string? input, out long id) =>
        long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    internal static bool CanUse(string? token) => token is { Length: > 0 and <= 1024 } && !string.IsNullOrWhiteSpace(token);

    internal static void Set(HttpContext http, IDataProtectionProvider protection, long id, string token)
    {
        var formId = RandomNumberGenerator.GetHexString(32);
        var raw = string.Create(CultureInfo.InvariantCulture, $"{id}:{formId}:{token}");
        http.Response.Cookies.Append(Cookie, protection.CreateProtector(Purpose).Protect(raw), Options(http));
    }

    internal static PasswordResetGrant? Read(HttpContext http, IDataProtectionProvider protection)
    {
        if (!http.Request.Cookies.TryGetValue(Cookie, out var cookie) || string.IsNullOrEmpty(cookie))
            return null;

        try
        {
            var parts = protection.CreateProtector(Purpose).Unprotect(cookie).Split(':', 3);
            return parts.Length == 3 && TryUserId(parts[0], out var id) && parts[1].Length == 32 && CanUse(parts[2])
                ? new PasswordResetGrant(id, parts[2], parts[1]) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    internal static void Clear(HttpContext http) => http.Response.Cookies.Delete(Cookie, Options(http));

    private static CookieOptions Options(HttpContext http) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = http.Request.PathBase.Add(new PathString("/account/reset-password")).Value,
    };
}
