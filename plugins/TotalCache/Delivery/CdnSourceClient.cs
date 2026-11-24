using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Plugins.TotalCache;

internal sealed record CdnSourceFile(FileStream Content, string ContentType, string Version, string? CacheControl) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>通过部署绑定的源站读取已公开的文件。临时流允许大文件上传和供应商重试。</summary>
internal sealed partial class CdnSourceClient(CdnHttp http, CdnDeployment deployment)
{
    private const long MaximumSourceBytes = 64L * 1024 * 1024;
    private const long MaximumStylesheetBytes = 4L * 1024 * 1024;

    internal async Task<CdnSourceFile?> ReadAsync(Uri origin, string path, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMinutes(2));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, path));
        request.Headers.Host = deployment.SiteAddress?.Authority;
        request.Headers.Accept.ParseAdd("*/*");
        request.Headers.AcceptEncoding.ParseAdd("identity");
        using var response = await ReadPublicAsync(request, budget.Token);
        if (response is null || response.StatusCode == HttpStatusCode.NoContent ||
            response.Headers.CacheControl is { Private: true } or { NoStore: true } || response.Headers.Contains("Set-Cookie"))
        {
            return null;
        }
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Any(static coding => coding != "identity"))
            throw new CdnProviderException("源站未提供完整的公开文件。");
        if (response.Content.Headers.ContentLength > MaximumSourceBytes)
            throw new CdnProviderException("源站公开文件超过 CDN 同步大小限制。");

        var format = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        if (format.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            return null;

        var temp = Path.Combine(Path.GetTempPath(), $"netpress-cdn-{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(budget.Token);
            var buffer = new byte[65536];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, budget.Token)) > 0)
            {
                total += read;
                if (total > MaximumSourceBytes)
                    throw new CdnProviderException("源站公开文件超过 CDN 同步大小限制。");
                await file.WriteAsync(buffer.AsMemory(0, read), budget.Token);
            }
            file.Position = 0;
            var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, budget.Token));
            file.Position = 0;
            return new CdnSourceFile(file, format, digest, response.Headers.CacheControl?.ToString());
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    private async Task<HttpResponseMessage?> ReadPublicAsync(HttpRequestMessage request, CancellationToken token)
    {
        try
        {
            return await http.SendAsync(request, token);
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || (int?)error.StatusCode is >= 300 and < 400)
        {
            return null;
        }
    }

    internal static async Task<string[]?> PrepareStylesheetAsync(CdnSourceFile file, Uri origin, Uri delivery, string path, CancellationToken token)
    {
        if (!file.ContentType.StartsWith("text/css", StringComparison.OrdinalIgnoreCase))
            return [];
        if (file.Content.Length > MaximumStylesheetBytes)
            return null;

        using var reader = new StreamReader(file.Content, Encoding.UTF8, true, 4096, leaveOpen: true);
        var css = await reader.ReadToEndAsync(token);
        file.Content.Position = 0;
        var from = new Uri(origin, path);
        var prefix = delivery.AbsolutePath.TrimEnd('/');
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var prefixes = new List<int>();
        foreach (Match match in StylesheetLinks().Matches(css))
        {
            if (!match.Groups["url"].Success)
                continue;
            var value = match.Groups["url"].Value.Trim();
            if (value.Length == 0 || value[0] == '#' || value.StartsWith("//", StringComparison.Ordinal) ||
                Uri.TryCreate(value, UriKind.Absolute, out _) && value[0] != '/')
            {
                continue;
            }
            if (value.Contains('\\') ||
                !Uri.TryCreate(from, value, out var target) || target.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
            {
                return null;
            }
            paths.Add(target.AbsolutePath);
            if (value[0] == '/' && prefix.Length > 0)
            {
                var raw = match.Groups["url"];
                prefixes.Add(raw.Index + raw.Value.Length - raw.Value.TrimStart().Length);
            }
        }
        if (prefixes.Count > 0)
        {
            var rewrite = new StringBuilder(css);
            for (var i = prefixes.Count - 1; i >= 0; i--)
                rewrite.Insert(prefixes[i], prefix);
            file.Content.SetLength(0);
            await using var writer = new StreamWriter(file.Content, reader.CurrentEncoding, 4096, leaveOpen: true);
            await writer.WriteAsync(rewrite.ToString().AsMemory(), token);
            await writer.FlushAsync(token);
            file.Content.Position = 0;
        }
        return [.. paths.Order(StringComparer.Ordinal)];
    }

    [GeneratedRegex("/\\*.*?\\*/|url\\(\\s*(?:\"(?<url>[^\"]*)\"|'(?<url>[^']*)'|(?<url>[^)]+))\\s*\\)|@import\\s+(?:\"(?<url>[^\"]*)\"|'(?<url>[^']*)')|\"(?:\\\\.|[^\"\\\\])*\"|'(?:\\\\.|[^'\\\\])*'", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, 2000)]
    private static partial Regex StylesheetLinks();
}
