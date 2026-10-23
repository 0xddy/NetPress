using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

namespace NetPress.Admin.Services;

/// <summary>静态页表单提交后的结果：写进闪存 cookie <c>np_flash</c>（URL 编码的 JSON <c>{tone,text}</c>），npui.js 在下一页读出来弹 toast 并删掉（35 G5）。</summary>
public static class AdminFlash
{
    /// <summary>cookie 名。</summary>
    public const string CookieName = "np_flash";

    /// <summary>写一条。</summary>
    /// <param name="response">响应。</param>
    /// <param name="tone"><c>success</c> / <c>info</c> / <c>warning</c> / <c>error</c>。</param>
    /// <param name="text">一句话。</param>
    public static void Set(HttpResponse response, string tone, string text)
    {
        ArgumentNullException.ThrowIfNull(response);
        var json = JsonSerializer.Serialize(new FlashMessage(tone, text), FlashJsonContext.Default.FlashMessage);
        // Cookies.Append 自己会做一次 URL 编码（npui.js 的 readCookie 解一次），这里不能再编码
        response.Cookies.Append(CookieName, json, new CookieOptions { Path = "/", HttpOnly = false, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(5) });
    }

    /// <summary>成功。</summary>
    /// <param name="response">响应。</param>
    /// <param name="text">一句话。</param>
    public static void Success(HttpResponse response, string text) => Set(response, "success", text);

    /// <summary>出错。</summary>
    /// <param name="response">响应。</param>
    /// <param name="text">一句话。</param>
    public static void Error(HttpResponse response, string text) => Set(response, "error", text);
}

/// <summary>闪存里的一条。</summary>
/// <param name="Tone">色调。</param>
/// <param name="Text">文字。</param>
public sealed record FlashMessage(string Tone, string Text);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(FlashMessage))]
internal sealed partial class FlashJsonContext : JsonSerializerContext
{
}
