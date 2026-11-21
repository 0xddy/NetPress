using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Plugins.TotalCache;

/// <summary>依据供应商控制面校验当前分发绑定，并在相同范围内清理缓存。</summary>
internal sealed class HttpEdgeProviders(CdnHttp http) : ICdnEdgeProvider
{
    public bool Handles(string provider) => provider is "bunnycdn" or "cloudflare" or "transparentcdn" or "rackspace_cdn";

    public Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken) =>
        ExecuteAsync(connection, null, cancellationToken);

    public Task<CdnReceipt> PurgeAsync(CdnConnection connection, CdnEdgeTarget target, CancellationToken cancellationToken) =>
        ExecuteAsync(connection, target, cancellationToken);

    private Task<CdnReceipt> ExecuteAsync(CdnConnection connection, CdnEdgeTarget? target, CancellationToken token) => connection.Provider switch
    {
        "bunnycdn" => BunnyAsync(connection, target, token),
        "cloudflare" => CloudflareAsync(connection, target, token),
        "transparentcdn" => TransparentAsync(connection, target, token),
        "rackspace_cdn" => RackspaceAsync(connection, target, token),
        _ => throw new CdnProviderException("未知的 CDN 供应商。"),
    };

    private async Task<CdnReceipt> BunnyAsync(CdnConnection connection, CdnEdgeTarget? target, CancellationToken token)
    {
        var api = connection.Endpoint("ApiEndpoint", "https://api.bunny.net");
        var pullZone = Segment(connection, "PullZoneId");
        var key = HeaderValue(connection.Require("AccessKey"));
        var zone = Join(api, "/pullzone/" + pullZone);
        using var probe = Request(HttpMethod.Get, zone, "AccessKey", key);
        var data = await JsonAsync(probe, token);
        var host = connection.PublicBase.IdnHost;
        var hosts = Items(data, "Hostnames");
        if (!NumberEquals(data, "Id", pullZone) || !hosts.Any(item => HostEquals(Text(item, "Value"), host)))
            throw WrongBinding();
        if (target is null)
            return CdnReceipt.Completed;

        var shared = hosts.Any(item => !Flag(item, "IsSystemHostname") && !HostEquals(Text(item, "Value"), host));
        if (shared && !Flag(data, "EnableHostnameVary"))
            throw new CdnProviderException("Bunny 共享分发须开启按主机区分缓存。");

        if (target.All && !shared && connection.PublicBase.AbsolutePath == "/")
        {
            using var purge = Request(HttpMethod.Post, Join(zone, "/purgeCache"), "AccessKey", key);
            await ExpectAsync(purge, HttpStatusCode.NoContent, token);
            return CdnReceipt.Completed;
        }

        var urls = target.All ? [DirectoryUrl(connection) + "*"] : Urls(connection, target);
        if (!target.All)
        {
            var separateQueries = Property(data, "IgnoreQueryStrings").ValueKind == JsonValueKind.False;
            if (target.Paths.Any(path => Uri.UnescapeDataString(path).Contains('*') ||
                !separateQueries && (path.EndsWith('/') || path.Contains('?'))))
            {
                throw new CdnProviderException("Bunny 当前缓存键无法精确清理该地址。");
            }
        }
        foreach (var url in urls)
        {
            var route = "/purge?url=" + Uri.EscapeDataString(url) + "&async=false&exactPath=" + (target.All ? "false" : "true");
            using var purge = Request(HttpMethod.Post, Join(api, route), "AccessKey", key);
            await ExpectAsync(purge, HttpStatusCode.OK, token);
        }
        return CdnReceipt.Completed;
    }

    private async Task<CdnReceipt> CloudflareAsync(CdnConnection connection, CdnEdgeTarget? target, CancellationToken token)
    {
        var api = connection.Endpoint("ApiEndpoint", "https://api.cloudflare.com/client/v4");
        var zoneId = Segment(connection, "ZoneId");
        var zone = Join(api, "/zones/" + zoneId);
        var auth = "Bearer " + HeaderValue(connection.Require("ApiToken"));
        using var probe = Request(HttpMethod.Get, zone, "Authorization", auth);
        var data = await JsonAsync(probe, token);
        var result = Property(data, "result");
        var zoneName = Text(result, "name");
        var host = connection.PublicBase.IdnHost;
        if (!Flag(data, "success") || Text(result, "id") != zoneId || string.IsNullOrWhiteSpace(zoneName) ||
            !(HostEquals(host, zoneName) || host.EndsWith("." + zoneName, StringComparison.OrdinalIgnoreCase)))
        {
            throw WrongBinding();
        }
        if (target is null)
            return CdnReceipt.Completed;

        var byHost = connection.PublicBase.AbsolutePath == "/";
        var field = target.All ? (byHost ? "hosts" : "prefixes") : "files";
        string[] selectors = target.All ? [byHost ? host : host + DirectoryPath(connection)] : Urls(connection, target);
        foreach (var batch in selectors.Chunk(30))
        {
            using var purge = Request(HttpMethod.Post, Join(zone, "/purge_cache"), "Authorization", auth,
                new JsonObject { [field] = Strings(batch) });
            if (!Flag(await JsonAsync(purge, token), "success"))
                throw new CdnProviderException("Cloudflare 未受理清理请求。");
        }
        return CdnReceipt.Accepted;
    }

    private async Task<CdnReceipt> TransparentAsync(CdnConnection connection, CdnEdgeTarget? target, CancellationToken token)
    {
        var api = connection.Endpoint("ApiEndpoint", "https://api.transparentcdn.com/v1");
        using var login = new HttpRequestMessage(HttpMethod.Post, Join(api, "/oauth2/access_token/"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = connection.Require("ClientId"),
                ["client_secret"] = connection.Require("ClientSecret"),
            }),
        };
        var auth = "Bearer " + HeaderValue(Text(await JsonAsync(login, token), "access_token"));
        var company = Segment(connection, "CompanyId");
        var prefix = Join(api, "/companies/" + company);
        using var probe = Request(HttpMethod.Get, Join(prefix, "/sites/"), "Authorization", auth);
        var sites = await JsonAsync(probe, token);
        if (sites.ValueKind != JsonValueKind.Array || !sites.EnumerateArray().Any(site =>
            Flag(site, "active") && NumberEquals(site, "company", company) &&
            IsSiteUrl(Text(site, "url"), connection.PublicBase)))
        {
            throw WrongBinding();
        }
        if (target is null)
            return CdnReceipt.Completed;

        var urls = target.All ? [DirectoryUrl(connection)] : Urls(connection, target);
        foreach (var batch in urls.Chunk(30))
        {
            var payload = new JsonObject { ["urls"] = Strings(batch) };
            if (target.All)
                payload["ban"] = "1";
            using var purge = Request(HttpMethod.Post, Join(prefix, "/invalidate/"), "Authorization", auth, payload);
            // 206 表示仅处理了某些 URL，必须把整个批次留待重试。
            await ExpectAsync(purge, HttpStatusCode.OK, token);
        }
        return CdnReceipt.Accepted;
    }

    private async Task<CdnReceipt> RackspaceAsync(CdnConnection connection, CdnEdgeTarget? target, CancellationToken token)
    {
        var identity = connection.Endpoint("IdentityEndpoint", "https://identity.api.rackspacecloud.com/v2.0/tokens");
        using var login = new HttpRequestMessage(HttpMethod.Post, identity)
        {
            Content = JsonBody(new JsonObject
            {
                ["auth"] = new JsonObject
                {
                    ["RAX-KSKEY:apiKeyCredentials"] = new JsonObject
                    {
                        ["username"] = connection.Require("Username"),
                        ["apiKey"] = connection.Require("ApiKey"),
                    },
                },
            }),
        };
        var access = Property(await JsonAsync(login, token), "access");
        var auth = HeaderValue(Text(Property(access, "token"), "id"));
        var region = connection.Options["Region"];
        var endpoint = Items(access, "serviceCatalog").Where(item => Text(item, "type") == "rax:cdn")
            .SelectMany(item => Items(item, "endpoints")).FirstOrDefault(item =>
                string.IsNullOrEmpty(region) || string.Equals(Text(item, "region"), region, StringComparison.OrdinalIgnoreCase));
        if (Text(endpoint, "publicURL") is not { Length: > 0 } baseUrl)
            throw WrongBinding();
        var service = Join(connection.Endpoint("ApiEndpoint", baseUrl), "/services/" + Segment(connection, "ServiceId"));
        using var probe = Request(HttpMethod.Get, service, "X-Auth-Token", auth);
        var data = await JsonAsync(probe, token);
        var domains = Items(data, "domains");
        var host = connection.PublicBase.IdnHost;
        if (!domains.Any(item => HostEquals(Text(item, "domain"), host)))
            throw WrongBinding();
        if (target is null)
            return CdnReceipt.Completed;
        // 此 API 接受服务内的相对路径，无法在共用服务里指定要清理的域名。
        if (domains.Any(item => !HostEquals(Text(item, "domain"), host)))
            throw new CdnProviderException("Rackspace 缓存清理须使用本站专用的 CDN 服务。");

        string[] queries;
        if (target.All)
        {
            queries = connection.PublicBase.AbsolutePath == "/" ? ["all=true"] :
                ["hard=false&url=" + Uri.EscapeDataString(DirectoryPath(connection) + "*")];
        }
        else
        {
            queries = target.Paths.Select(path => "url=" + Uri.EscapeDataString(path)).ToArray();
        }
        foreach (var query in queries)
        {
            using var purge = Request(HttpMethod.Delete, Join(service, "/assets?" + query), "X-Auth-Token", auth);
            await ExpectAsync(purge, HttpStatusCode.Accepted, token);
        }
        return CdnReceipt.Accepted;
    }

    private async Task<JsonElement> JsonAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var response = await http.SendAsync(request, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            return json.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new CdnProviderException("CDN 控制面返回了无效的 JSON。");
        }
    }

    private async Task ExpectAsync(HttpRequestMessage request, HttpStatusCode status, CancellationToken token)
    {
        using var response = await http.SendAsync(request, token);
        if (response.StatusCode != status)
            throw new CdnProviderException("CDN 控制面未确认完整处理本次请求。");
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri uri, string header, string value, JsonObject? body = null)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add(header, value);
        if (body is not null)
            request.Content = JsonBody(body);
        return request;
    }

    private static StringContent JsonBody(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static JsonArray Strings(IEnumerable<string> values)
    {
        var items = new JsonArray();
        foreach (var value in values)
            items.Add(JsonValue.Create(value));
        return items;
    }

    private static string Segment(CdnConnection connection, string key)
    {
        var value = connection.Require(key);
        if (value.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new CdnProviderException("CDN 资源标识无效。");
        return value;
    }

    private static string HeaderValue(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.All(c => c > ' ' && c < 127)
            ? value : throw new CdnProviderException("CDN 控制面的授权信息无效。");

    private static bool IsSiteUrl(string? value, Uri address) =>
        HostEquals(value, address.IdnHost) ||
        (Uri.TryCreate(value, UriKind.Absolute, out var uri) && HostEquals(uri.IdnHost, address.IdnHost) && uri.AbsolutePath == "/");
    private static bool HostEquals(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static CdnProviderException WrongBinding() => new("CDN 账户或分发与当前公开主机不匹配。");

    private static JsonElement Property(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child) ? child : default;
    private static string? Text(JsonElement value, string key) =>
        Property(value, key) is { ValueKind: JsonValueKind.String } child ? child.GetString() : null;
    private static bool NumberEquals(JsonElement value, string key, string expected) =>
        Property(value, key) is { ValueKind: JsonValueKind.Number } child && child.GetRawText() == expected;
    private static bool Flag(JsonElement value, string key) => Property(value, key).ValueKind == JsonValueKind.True;
    private static JsonElement.ArrayEnumerator Items(JsonElement value, string key) =>
        Property(value, key) is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : throw WrongBinding();

    private static Uri Join(Uri root, string route) => new(root.AbsoluteUri.TrimEnd('/') + route);
    private static string DirectoryPath(CdnConnection connection) => connection.PublicBase.AbsolutePath.TrimEnd('/') + "/";
    private static string DirectoryUrl(CdnConnection connection) => connection.PublicBase.GetLeftPart(UriPartial.Authority) + DirectoryPath(connection);
    private static string[] Urls(CdnConnection connection, CdnEdgeTarget target) =>
        target.Paths.Select(path => connection.PublicBase.GetLeftPart(UriPartial.Authority) + path).ToArray();
}
