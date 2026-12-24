using System.Text.Json;
using System.Text.Json.Serialization;
using NetPress.Users;

namespace NetPress.Api.Models;

/// <summary>登记 OAuth 公共客户端的请求体。</summary>
public sealed class OAuthApplicationCreateRequest
{
    /// <summary>应用显示名称。</summary>
    public string? Name { get; set; }

    /// <summary>允许的回调地址（HTTPS、回环 HTTP 或 RFC 8252 单斜杠反向域名私有 Scheme），至少提供一项。</summary>
    public string[]? RedirectUris { get; set; }

    /// <summary>允许申请的业务能力与协议范围（如 <c>offline_access</c>），省略时为空数组。</summary>
    public string[]? Scopes { get; set; } = [];
}

/// <summary>已登记的 OAuth 应用列表。</summary>
public sealed class OAuthApplicationsResponse
{
    /// <summary>应用列表。</summary>
    public IReadOnlyList<OAuthApplication> Items { get; set; } = [];
}

/// <summary>当前用户有效的 OAuth 授权列表。</summary>
public sealed class OAuthGrantsResponse
{
    /// <summary>授权列表。</summary>
    public IReadOnlyList<OAuthGrant> Items { get; set; } = [];
}

/// <summary>OAuth 管理端点的源生成 JSON 元数据。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(OAuthApplicationCreateRequest))]
[JsonSerializable(typeof(OAuthApplicationsResponse))]
[JsonSerializable(typeof(OAuthApplication))]
[JsonSerializable(typeof(OAuthGrantsResponse))]
[JsonSerializable(typeof(OAuthGrant))]
internal sealed partial class OAuthApplicationJsonContext : JsonSerializerContext;
