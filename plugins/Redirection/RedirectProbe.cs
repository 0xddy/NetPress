using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace NetPress.Plugins.Redirection;

/// <summary>主动、匿名的 HTTP 检查；本机仅连接当前监听端口，远端复用公网 DNS 绑定策略。</summary>
internal sealed class RedirectProbe(TimeProvider clock) : IDisposable
{
    private static readonly HttpRequestOptionsKey<IPAddress?> LocalAddressKey = new("NetPress.Redirection.LocalAddress");
    private readonly HttpClient _localClient = CreateClient(ConnectLocalAsync);
    private readonly HttpClient _remoteClient = CreateClient(RemotePassThrough.ConnectAsync);

    private static HttpClient CreateClient(Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connectCallback)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            MaxResponseHeadersLength = 32,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = connectCallback,
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static async ValueTask<Stream> ConnectLocalAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var port = context.DnsEndPoint.Port;
        var candidates = new List<IPAddress>(3);
        if (context.InitialRequestMessage.Options.TryGetValue(LocalAddressKey, out var preferred) && preferred is not null)
        {
            var normalized = preferred.IsIPv4MappedToIPv6 ? preferred.MapToIPv4() : preferred;
            if (IPAddress.IsLoopback(normalized))
                candidates.Add(normalized);
        }
        if (!candidates.Contains(IPAddress.Loopback))
            candidates.Add(IPAddress.Loopback);
        if (!candidates.Contains(IPAddress.IPv6Loopback))
            candidates.Add(IPAddress.IPv6Loopback);

        foreach (var address in candidates)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                if (ct.IsCancellationRequested)
                    throw;
            }
        }
        throw new SocketException((int)SocketError.ConnectionRefused);
    }

    public async Task<JsonObject> CheckAsync(HttpContext http, CheckRequest request)
    {
        if (request.Method is not ("GET" or "HEAD"))
            RuleValidation.Invalid("method", "Real HTTP checks support GET and HEAD only.");
        var origin = new Uri(http.Request.Scheme + "://" + http.Request.Host + "/");
        var firstUrl = new Uri(origin, request.Url);
        bool Local(Uri value) => value.Scheme == origin.Scheme && value.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase) && value.Port == origin.Port && value.Port == http.Connection.LocalPort;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, http.RequestAborted);
        var chain = new JsonArray();
        var result = new JsonObject { ["mode"] = "http", ["chain"] = chain, ["matched"] = false, ["loop"] = false };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var url = firstUrl;
        try
        {
            for (var hop = 0; hop < 8; hop++)
            {
                var isLocal = Local(url);
                if (!RuleValidation.SafeTarget(url.AbsoluteUri) || !isLocal && url.Port is not (80 or 443))
                    throw new HttpRequestException();
                if (!seen.Add(url.AbsoluteUri))
                { result["loop"] = true; break; }
                using var outgoing = new HttpRequestMessage(new HttpMethod(request.Method), url);
                if (isLocal)
                    outgoing.Options.Set(LocalAddressKey, http.Connection.LocalIpAddress);
                outgoing.Headers.UserAgent.ParseAdd("NetPress-Redirection-Check/1.0");
                // 检查不继承管理员 Cookie、Authorization 或用户输入的认证头。
                foreach (var name in new[] { "User-Agent", "Accept-Language" })
                {
                    var value = request.Headers.FirstOrDefault(header => header.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
                    if (value is null)
                        continue;
                    if (value.Length > 4096 || RuleValidation.HasControls(value))
                        RuleValidation.Invalid("headers", "Enter valid request headers.");
                    outgoing.Headers.Remove(name);
                    outgoing.Headers.TryAddWithoutValidation(name, value);
                }
                var client = isLocal ? _localClient : _remoteClient;
                using var response = await client.SendAsync(outgoing, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                var code = (int)response.StatusCode;
                var target = response.Headers.Location?.ToString() ?? "";
                var redirectBy = response.Headers.TryGetValues("X-Redirect-By", out var values) ? string.Join(", ", values) : "";
                var redirect = code is 301 or 302 or 303 or 307 or 308;
                chain.Add(new JsonObject { ["url"] = url.AbsoluteUri, ["code"] = code, ["target"] = target, ["action"] = redirect ? "url" : "response", ["redirectBy"] = redirectBy });
                if (hop == 0)
                {
                    result["code"] = code;
                    result["target"] = target;
                    result["redirectBy"] = redirectBy;
                    result["matched"] = redirect;
                    result["action"] = redirect ? "url" : "response";
                }
                result["finalCode"] = code;
                if (!redirect || target.Length == 0)
                    break;
                if (!Uri.TryCreate(url, target, out var next))
                    throw new HttpRequestException();
                url = next;
                if (seen.Contains(url.AbsoluteUri))
                { result["loop"] = true; break; }
                if (hop == 7)
                    result["truncated"] = true;
            }
        }
        catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested)
        { result["error"] = "The HTTP check timed out."; }
        catch (Exception error) when (error is HttpRequestException or SocketException)
        { result["error"] = "The HTTP check could not reach this address. Remote checks require a public HTTP(S) address on port 80 or 443."; }
        Expectations(result, request, firstUrl);
        return result;
    }

    public static void Expectations(JsonObject result, CheckRequest request, Uri source)
    {
        var checks = new JsonObject();
        if (request.ExpectedCode is { } code)
            checks["code"] = result["code"]?.GetValue<int>() == code;
        if (request.ExpectedTarget.Length > 0)
        {
            var target = result["target"]?.GetValue<string>();
            checks["target"] = target is { Length: > 0 } && Uri.TryCreate(source, target, out var actual) && Uri.TryCreate(source, request.ExpectedTarget, out var expected) && actual == expected;
        }
        if (request.ExpectedRuleId is { } id && request.Mode == "simulate")
            checks["rule"] = result["ruleId"]?.GetValue<long>() == id;
        if (checks.Count > 0)
        {
            result["expectations"] = checks;
            result["expectedMatch"] = checks.All(static item => item.Value?.GetValue<bool>() == true);
        }
    }

    public void Dispose()
    {
        _localClient.Dispose();
        _remoteClient.Dispose();
    }
}
