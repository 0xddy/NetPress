using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using NetPress.Comments;
using NetPress.Sites;

namespace NetPress.Routing;

/// <summary>只在用户明确同意后保存评论联系资料；不参与用户认证或评论状态判定。</summary>
internal sealed class CommenterCookies : ICommenterCookies
{
    private const string CookieName = "np_comment_author";
    // JSON 仅进入受保护的 cookie；使用紧凑 UTF-8，避免合法的长中文资料膨胀超过浏览器 cookie 大小。
    private static readonly CommenterCookieJsonContext Json = new(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    private readonly IHttpContextAccessor _http;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _time;
    private readonly string _path;

    public CommenterCookies(IHttpContextAccessor http, IDataProtectionProvider protection, TimeProvider time, ISiteInfo site)
    {
        _http = http;
        _time = time;
        var url = new Uri(site.Current.Url, UriKind.Absolute);
        _path = string.IsNullOrEmpty(url.AbsolutePath) ? "/" : url.AbsolutePath;
        _protector = protection.CreateProtector("NetPress.CommenterCookies", url.GetLeftPart(UriPartial.Path).TrimEnd('/'));
    }

    public CommenterDetails? Read()
    {
        if (_http.HttpContext?.Request.Cookies[CookieName] is not { Length: > 0 and <= 4096 } value)
            return null;
        try
        {
            var payload = JsonSerializer.Deserialize(_protector.Unprotect(value), Json.CommenterCookiePayload);
            return payload is not null && payload.Expires > _time.GetUtcNow() &&
                payload.Details is { Name.Length: <= 100, Email.Length: <= 254, Url.Length: <= 200 } details ? details : null;
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    public void Write(CommenterDetails? details)
    {
        if (_http.HttpContext is not { } http)
            return;
        var options = new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = _path, IsEssential = false };
        if (details is null)
        {
            if (http.Request.Cookies.ContainsKey(CookieName))
                http.Response.Cookies.Delete(CookieName, options);
            return;
        }
        options.Expires = _time.GetUtcNow().AddDays(365);
        var payload = new CommenterCookiePayload { Details = details, Expires = options.Expires.Value };
        http.Response.Cookies.Append(CookieName, _protector.Protect(JsonSerializer.Serialize(payload, Json.CommenterCookiePayload)), options);
    }
}

/// <summary>保护串内部的有期载荷，不进入公开 JSON API。</summary>
internal sealed class CommenterCookiePayload
{
    public CommenterDetails? Details { get; set; }
    public DateTimeOffset Expires { get; set; }
}

[JsonSerializable(typeof(CommenterCookiePayload))]
internal sealed partial class CommenterCookieJsonContext : JsonSerializerContext;
