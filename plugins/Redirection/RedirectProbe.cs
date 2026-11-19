using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace NetPress.Plugins.Redirection;

/// <summary>主动、匿名的 HTTP 检查；本机仅连接当前监听端口，远端复用公网 DNS 绑定策略。</summary>
internal sealed class RedirectProbe(TimeProvider clock)
{
    public async Task<JsonObject> CheckAsync(HttpContext http, CheckRequest request)
    {
        if (request.Method is not ("GET" or "HEAD"))
            RuleValidation.Invalid("method", "Real HTTP checks support GET and HEAD only.");
        var origin = new Uri(http.Request.Scheme + "://" + http.Request.Host + "/");
        var firstUrl = new Uri(origin, request.Url);
        bool Local(Uri value) => value.Scheme == origin.Scheme && value.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase) && value.Port == origin.Port && value.Port == http.Connection.LocalPort;
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            MaxResponseHeadersLength = 32,
            ConnectCallback = async (context, ct) =>
            {
                if (context.InitialRequestMessage.RequestUri is { } uri && Local(uri))
                {
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, http.Connection.LocalPort), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch { socket.Dispose(); throw; }
                }
                return await RemotePassThrough.ConnectAsync(context, ct);
            },
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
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
                if (!RuleValidation.SafeTarget(url.AbsoluteUri) || !Local(url) && url.Port is not (80 or 443))
                    throw new HttpRequestException();
                if (!seen.Add(url.AbsoluteUri))
                { result["loop"] = true; break; }
                using var outgoing = new HttpRequestMessage(new HttpMethod(request.Method), url);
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
}
