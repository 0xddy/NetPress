using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Plugins.TotalCache;

internal static class HttpObjectRequests
{
    internal static Uri AppendPath(Uri address, string relative) => new(address.AbsoluteUri.TrimEnd('/') + "/" + relative);

    internal static string EscapeKey(string key) => string.Join('/', SplitKey(key).Select(Uri.EscapeDataString));

    internal static string[] SplitKey(string key)
    {
        var names = key.Split('/');
        if (names.Any(name => name is "" or "." or ".." || name.Contains('\\') || name.Any(char.IsControl)))
            throw new CdnProviderException("CDN 对象路径无效。");
        return names;
    }

    internal static HttpContent Content(CdnObject file)
    {
        var content = new ObjectContent(file);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(file.ContentType);
        content.Headers.ContentLength = file.Length;
        return content;
    }

    internal static StringContent JsonContent(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private const long MaximumJsonBytes = 4 * 1024 * 1024;

    internal static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await response.Content.LoadIntoBufferAsync(MaximumJsonBytes, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new CdnProviderException("CDN 供应商返回的 JSON 响应过大。");
        }
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new CdnProviderException("CDN 供应商返回了无效的 JSON 响应。");
        }
    }

    internal static JsonElement Property(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    internal static string? Text(this JsonElement value, string name)
    {
        var property = value.Property(name);
        return property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    }

    private sealed class ObjectContent(CdnObject file) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = file.Length;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => file.Content.CopyToAsync(stream);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            file.Content.CopyToAsync(stream, cancellationToken);
    }
}
