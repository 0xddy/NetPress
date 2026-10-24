using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

namespace NetPress.Admin.Services;

/// <summary>
/// 一次后台请求的脚本随机数（CSP nonce）：16 字节随机数的 32 位小写十六进制（十六进制里没有 + / =，写进属性不会变实体）。
/// 值存在 <see cref="HttpContext.Items"/> 上，所以发头的中间件与渲染页面的组件取到的是同一个。请求作用域。
/// </summary>
public sealed class AdminNonce(IHttpContextAccessor? accessor)
{
    private const string ItemKey = "netpress.admin.nonce";

    private string? _value;

    /// <summary>本次请求的随机数；没有请求（交互式电路）时每个作用域一个。</summary>
    public string Value => _value ??= accessor?.HttpContext is { } http ? For(http) : Create();

    /// <summary>取某个请求的随机数，没有就现生成一个记上。</summary>
    /// <param name="http">请求。</param>
    /// <returns>随机数。</returns>
    public static string For(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.Items.TryGetValue(ItemKey, out var existing) && existing is string value)
        {
            return value;
        }

        var created = Create();
        http.Items[ItemKey] = created;
        return created;
    }

    private static string Create() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}
