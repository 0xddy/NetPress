using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Plugins.TotalCache;

/// <summary>通过 Rackspace Identity 查找地区对应的 Cloud Files 存储端点。</summary>
internal sealed class RackspaceCloudFilesObjectProvider(CdnHttp http) : ICdnObjectProvider
{
    public bool Handles(string provider) => provider == "rscf";

    public async Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        var session = await AuthenticateAsync(connection, cancellationToken);
        var key = CdnObjectKeys.Probe(connection);
        await using var data = new MemoryStream([1]);
        await PutAsync(session, new CdnObject(key, data, "application/octet-stream", data.Length, "no-store"), cancellationToken);
        try
        {
            using var request = ObjectRequest(session, HttpMethod.Head, key);
            using var response = await http.SendAsync(request, cancellationToken);
            if (response.Content.Headers.ContentLength != data.Length)
                throw new CdnProviderException("Rackspace Cloud Files 测试对象长度不一致。");
        }
        finally
        {
            await DeleteObjectAsync(session, key, cancellationToken);
        }
    }

    public async Task UploadAsync(CdnConnection connection, CdnObject file, CancellationToken cancellationToken)
    {
        var session = await AuthenticateAsync(connection, cancellationToken);
        await PutAsync(session, file, cancellationToken);
    }

    public async Task DeleteAsync(CdnConnection connection, string key, CancellationToken cancellationToken)
    {
        var session = await AuthenticateAsync(connection, cancellationToken);
        await DeleteObjectAsync(session, key, cancellationToken);
    }

    private async Task PutAsync(Session session, CdnObject file, CancellationToken cancellationToken)
    {
        using var request = ObjectRequest(session, HttpMethod.Put, file.Key);
        request.Content = HttpObjectRequests.Content(file);
        if (file.CacheControl is { Length: > 0 } cacheControl)
            request.Headers.Add("Cache-Control", cacheControl);
        using var response = await http.SendAsync(request, cancellationToken);
    }

    private async Task DeleteObjectAsync(Session session, string key, CancellationToken cancellationToken)
    {
        using var request = ObjectRequest(session, HttpMethod.Delete, key);
        using var response = await http.SendAsync(request, HttpStatusCode.NotFound, cancellationToken);
    }

    private async Task<Session> AuthenticateAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        var region = connection.Require("Region");
        var container = connection.Require("Container");
        if (container is "." or ".." || container.Contains('/') || container.Contains('\\') || container.Any(char.IsControl))
            throw new CdnProviderException("Rackspace Cloud Files 容器名无效。");

        using var request = new HttpRequestMessage(HttpMethod.Post,
            connection.Endpoint("IdentityEndpoint", "https://identity.api.rackspacecloud.com/v2.0/tokens"));
        request.Content = HttpObjectRequests.JsonContent(new JsonObject
        {
            ["auth"] = new JsonObject
            {
                ["RAX-KSKEY:apiKeyCredentials"] = new JsonObject
                {
                    ["username"] = connection.Require("Username"),
                    ["apiKey"] = connection.Require("ApiKey"),
                },
            },
        });
        using var response = await http.SendAsync(request, cancellationToken);
        using var json = await HttpObjectRequests.ReadJsonAsync(response, cancellationToken);
        var access = json.RootElement.Property("access");
        var token = access.Property("token").Text("id");
        var catalog = access.Property("serviceCatalog");
        if (string.IsNullOrWhiteSpace(token) || token.Any(char.IsControl) || catalog.ValueKind != JsonValueKind.Array)
            throw new CdnProviderException("Rackspace Identity 未返回有效的存储授权。");

        foreach (var service in catalog.EnumerateArray())
        {
            var endpoints = service.Property("endpoints");
            if (service.Text("type") != "object-store" || service.Text("name") != "cloudFiles" || endpoints.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var endpoint in endpoints.EnumerateArray())
            {
                if (string.Equals(endpoint.Text("region"), region, StringComparison.OrdinalIgnoreCase) &&
                    CdnDeployment.TryPublicBase(endpoint.Text("publicURL"), true, out var address))
                {
                    return new Session(HttpObjectRequests.AppendPath(address, Uri.EscapeDataString(container)), token);
                }
            }
        }

        throw new CdnProviderException("Rackspace Identity 未返回指定地区的 Cloud Files 端点。");
    }

    private static HttpRequestMessage ObjectRequest(Session session, HttpMethod method, string key)
    {
        var request = new HttpRequestMessage(method, HttpObjectRequests.AppendPath(session.Container, HttpObjectRequests.EscapeKey(key)));
        request.Headers.Add("X-Auth-Token", session.Token);
        return request;
    }

    private sealed record Session(Uri Container, string Token);
}
