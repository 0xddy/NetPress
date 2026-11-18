using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Plugins.Redirection.Contracts;
using NetPress.Plugins.Redirection.Data;
using NetPress.Routing;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.Redirection;

internal sealed record RedirectDecision(RedirectRule? Rule, string Action, int Code, string Target);

/// <summary>一个真实请求的规则执行与收尾；身份条件不进缓存，内部重写共享原始日志上下文。</summary>
internal sealed partial class RedirectionRuntime(
    RedirectionStore store, IHooks hooks, ICurrentUser user, ICapabilityChecker capabilities,
    IContentStore contents, IPermalinkRouter router, IPublicRequestDispatcher dispatcher, ISiteInfo site,
    TimeProvider clock, RemotePassThrough remote, ILogger<RedirectionRuntime> logger)
{
    private HttpContext? _http;
    private RuleIndex? _index;
    private RedirectionSettings? _settings;
    private string _originalUrl = "";
    private bool _stopped;
    private bool _excludeLogs;
    private readonly List<RedirectDecision> _executed = [];
    private readonly HashSet<string> _visited = new(StringComparer.Ordinal);

    public async ValueTask<Takeover<IResult>> StartingAsync(HttpContext http, CancellationToken ct)
    {
        if (_http is null)
        {
            _http = http;
            _originalUrl = http.Request.PathBase + http.Request.Path + http.Request.QueryString;
            _index = await store.IndexAsync(ct);
            _settings = JsonSerializer.Deserialize(_index.SettingsJson, RedirectionJson.Default.RedirectionSettings) ?? new();
            http.Response.OnStarting(() =>
            {
                ApplyHeaders(http);
                return Task.CompletedTask;
            });
        }
        if (!_visited.Add(http.Request.Path + http.Request.QueryString))
            return Takeover.Handled<IResult>(Results.StatusCode(StatusCodes.Status508LoopDetected));
        return await RunAsync(http, null, ct);
    }

    public ValueTask<Takeover<IResult>> ResolvedAsync(RequestResolved resolved, CancellationToken ct) =>
        _http is null ? ValueTask.FromResult(Takeover.Unhandled<IResult>()) : RunAsync(_http, resolved.Request.Is404, ct);

    private async ValueTask<Takeover<IResult>> RunAsync(HttpContext http, bool? is404, CancellationToken ct)
    {
        if (_stopped)
            return Takeover.Unhandled<IResult>();
        var decision = await EvaluateAsync(http, is404, ct);
        if (decision is null)
            return Takeover.Unhandled<IResult>();
        _excludeLogs |= decision.Rule?.ExcludeLogs == true;
        _executed.Add(decision);
        if (decision.Action == "nothing")
        {
            _stopped = true;
            _excludeLogs = true;
            return Takeover.Unhandled<IResult>();
        }
        return Takeover.Handled<IResult>(new DecisionResult(this, decision));
    }

    /// <summary>供诊断模拟复用，不计数、不写日志、不执行外部 HTTP。</summary>
    public async Task<RedirectDecision?> EvaluateAsync(HttpContext http, bool? is404, CancellationToken ct)
    {
        _index ??= await store.IndexAsync(ct);
        _settings ??= JsonSerializer.Deserialize(_index.SettingsJson, RedirectionJson.Default.RedirectionSettings) ?? new();
        if (is404 is null && await SiteRedirectAsync(http, _settings.Site, ct) is { } siteTarget)
            return new(null, "url", 301, siteTarget);
        var path = http.Request.Path.Value ?? "/";
        var query = http.Request.QueryString.Value ?? "";
        var key = RuleValidation.SourceKey(path);
        var exact = _index.Exact.TryGetValue(key, out var found) ? found : [];
        var candidates = exact.Concat(_index.Regex).Select(static json => JsonSerializer.Deserialize(json, RedirectionJson.Default.RedirectRule)!)
            .OrderBy(static rule => rule.Position).ThenBy(static rule => rule.Id);
        foreach (var rule in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!UrlMatching.Match(rule, path, query, out var captures))
                    continue;
                // 较早的 404 条件尚不确定时，把整个优先级判断延后，不能先执行后面的普通规则。
                if (rule.Match == "page" && is404 is null)
                    return null;
                var matched = await ConditionAsync(rule, http, is404 == true, ct);
                var target = matched ? rule.Target : rule.UnmatchedTarget;
                if (rule.Action is "url" or "pass")
                {
                    if (target.Length == 0)
                        continue;
                    target = UrlMatching.Target(rule, target, captures, http, clock);
                    if (!RuleValidation.SafeTarget(target))
                    {
                        InvalidTarget(logger, rule.Id);
                        continue;
                    }
                }
                else if (!matched)
                {
                    continue;
                }
                if (rule.Action == "random")
                {
                    target = await RandomTargetAsync(ct) ?? "";
                    if (target.Length == 0)
                        continue;
                }
                if (rule.Action is "url" or "pass" or "random" && SameUrl(http, target))
                    return new(rule, "error", StatusCodes.Status508LoopDetected, "");
                return new(rule, rule.Action, rule.Code, target);
            }
            catch (RegexMatchTimeoutException)
            {
                RegexTimeout(logger, rule.Id);
            }
        }
        return null;
    }

    private async Task<bool> ConditionAsync(RedirectRule rule, HttpContext http, bool is404, CancellationToken ct)
    {
        var condition = rule.Condition;
        var expected = condition.Value;
        switch (rule.Match)
        {
            case "url":
                return true;
            case "page":
                return is404;
            case "login":
                return http.User.Identity?.IsAuthenticated == true;
            case "role":
                var profile = await user.GetUserAsync(ct);
                foreach (var name in RuleValidation.SplitValues(expected))
                {
                    if (profile?.IsInRole(name) == true || await capabilities.HasAsync(http.User, name, ct))
                        return true;
                }
                return false;
            case "ip":
                var address = ClientIp(http, _settings!);
                return address is not null && RuleValidation.SplitValues(expected).Any(range => IpRanges.Contains(range, address));
            case "server":
                var host = Uri.TryCreate(expected, UriKind.Absolute, out var server) && server.Scheme is "http" or "https" ? server.Host : expected;
                return string.Equals(host.TrimEnd('.'), http.Request.Host.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
            case "language":
                var requested = http.Request.Headers.AcceptLanguage.ToString().Split(',').Select(static value => value.Trim().Split(';', 2));
                return requested.Any(parts => (parts.Length == 1 || !parts[1].Trim().StartsWith("q=", StringComparison.OrdinalIgnoreCase) ||
                        (double.TryParse(parts[1].Trim()[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out var quality) && quality > 0)) &&
                    RuleValidation.SplitValues(expected).Any(language => language == "*" || parts[0].Equals(language, StringComparison.OrdinalIgnoreCase) || parts[0].StartsWith(language + "-", StringComparison.OrdinalIgnoreCase)));
            case "custom":
                return await hooks.ApplyAsync(RedirectionHooks.Condition.For(condition.Name), false, new ConditionContext(rule.Id, http, expected), ct);
            default:
                var actual = rule.Match switch
                {
                    "referrer" => http.Request.Headers.Referer.ToString(),
                    "agent" => http.Request.Headers.UserAgent.ToString(),
                    "cookie" => http.Request.Cookies[condition.Name] ?? "",
                    "header" => http.Request.Headers[condition.Name].ToString(),
                    _ => "",
                };
                return condition.Regex ? Regex.IsMatch(actual, expected, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)) : string.Equals(actual, expected, StringComparison.Ordinal);
        }
    }

    private async Task ExecuteAsync(HttpContext http, RedirectDecision decision)
    {
        if (decision.Action == "error")
        {
            http.Response.StatusCode = decision.Code;
            http.Response.Headers.CacheControl = "no-store";
            return;
        }
        if (decision.Action == "pass")
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var target = Absolute(http, decision.Target);
            var origin = Absolute(http, "/");
            if (target.Scheme.Equals(origin.Scheme, StringComparison.OrdinalIgnoreCase) && target.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase) && target.Port == origin.Port)
                await dispatcher.DispatchAsync(http, PathString.FromUriComponent(target.AbsolutePath), new QueryString(target.Query));
            else
                await remote.ExecuteAsync(http, target);
            return;
        }
        http.Response.StatusCode = decision.Code;
        // URI 编码后再写响应头，中文路径与查询仍可在真实 Kestrel 中跳转。
        var destination = Absolute(http, decision.Target);
        http.Response.Headers.Location = decision.Target.StartsWith('/') ? destination.PathAndQuery + destination.Fragment : destination.AbsoluteUri;
        if (decision.Rule is { Match: not "url" } || (decision.Rule?.Target.Contains("[user", StringComparison.Ordinal) ?? false) ||
            (decision.Rule?.UnmatchedTarget.Contains("[user", StringComparison.Ordinal) ?? false) || http.User.Identity?.IsAuthenticated == true || _settings!.HttpCacheSeconds == -1)
        {
            http.Response.Headers.CacheControl = "private, no-store";
        }
        else if (decision.Code == 301 && _settings!.HttpCacheSeconds != 0)
        {
            var duration = _settings.HttpCacheSeconds;
            http.Response.Headers.CacheControl = "public, max-age=" + duration.ToString(CultureInfo.InvariantCulture);
            http.Response.Headers.Expires = clock.GetUtcNow().AddSeconds(duration).ToString("R", CultureInfo.InvariantCulture);
        }
    }

    public async ValueTask CompletedAsync(RequestCompleted completed, CancellationToken ct)
    {
        if (_http is null || _settings is null)
            return;
        if (!_http.Response.HasStarted)
            ApplyHeaders(_http);
        try
        {
            var recorded = _executed.Where(static x => x.Rule is not null).DistinctBy(static x => x.Rule!.Id).ToArray();
            foreach (var decision in recorded)
                await store.RecordAsync(decision.Rule, null, _settings, ct);
            if (_excludeLogs)
                return;
            var own = _executed.LastOrDefault(static x => x.Action != "nothing");
            var is404 = completed.StatusCode == 404;
            var kind = is404 ? "404" : "redirect";
            var retain = is404 ? _settings.NotFoundLogDays : _settings.RedirectLogDays;
            var externalRedirect = _settings.LogExternalRedirects && completed.StatusCode is >= 300 and < 400 && _http.Response.Headers.Location.Count > 0;
            if (retain == 0 || (!is404 && own is null && !externalRedirect))
                return;
            var ip = ClientIp(_http, _settings);
            var headers = _settings.LogHeaders ? _http.Request.Headers.Where(static header => !SensitiveHeader(header.Key))
                .Take(50).ToDictionary(static header => header.Key, static header => Limit(header.Value.ToString(), 1000), StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>();
            await store.RecordAsync(null, new LogRow
            {
                Kind = kind,
                RuleId = own?.Rule?.Id,
                Url = Limit(_originalUrl, 4096),
                Target = Limit(_http.Response.Headers.Location.Count > 0 ? _http.Response.Headers.Location.ToString() : own?.Target ?? "", 4096),
                Code = completed.StatusCode,
                Method = Limit(_http.Request.Method, 16),
                Agent = Limit(_http.Request.Headers.UserAgent.ToString(), 1000),
                Referrer = Limit(_http.Request.Headers.Referer.ToString(), 4096),
                Ip = _settings.IpLogging == "none" || ip is null ? "" : _settings.IpLogging == "anonymize" ? Anonymize(ip) : ip.ToString(),
                IpAnonymized = _settings.IpLogging == "anonymize",
                Domain = Limit(_http.Request.Scheme + "://" + _http.Request.Host, 512),
                RedirectBy = own is not null ? "redirection" : is404 ? "" : Limit(_http.Response.Headers["X-Redirect-By"].ToString().ToLowerInvariant() is { Length: > 0 } source ? source : "netpress", 200),
                Headers = JsonSerializer.Serialize(headers, RedirectionJson.Default.DictionaryStringString),
            }, _settings, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 日志/统计属于附加结果，不能把已经成功的前台响应替换为 500。
            LoggingFailed(logger, exception);
        }
    }

    private void ApplyHeaders(HttpContext http)
    {
        foreach (var header in _settings!.Site.Headers)
        {
            var redirect = http.Response.StatusCode is >= 300 and < 400;
            if (header.Location == "all" || (header.Location == "redirect" && redirect) || (header.Location == "site" && !redirect))
                http.Response.Headers[header.Name] = header.Value;
        }
    }

    private async Task<string?> RandomTargetAsync(CancellationToken ct)
    {
        var query = new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published], VisitorVisibility = true, PageSize = 1, NoCache = true };
        var first = await contents.QueryAsync(query, ct);
        if (first.Total == 0)
            return null;
        var offset = RandomNumberGenerator.GetInt32(first.Total);
        var selected = offset == 0 ? first : await contents.QueryAsync(query with { Offset = offset }, ct);
        return selected.Items.Count > 0 ? router.PermalinkFor(selected.Items[0]) : null;
    }

    private async Task<string?> SiteRedirectAsync(HttpContext http, SiteRules rules, CancellationToken ct)
    {
        var request = http.Request;
        var suffix = request.PathBase + request.Path + request.QueryString;
        if (rules.Relocate.Length > 0)
        {
            var relocated = rules.Relocate + suffix;
            return SameUrl(http, relocated) ? null : relocated;
        }
        var host = request.Host;
        var scheme = rules.ForceHttps ? "https" : request.Scheme;
        if (rules.Aliases.Any(alias => alias.Equals(host.Host, StringComparison.OrdinalIgnoreCase)) && Uri.TryCreate(site.Current.Url, UriKind.Absolute, out var primary))
        {
            host = new HostString(primary.Host, primary.IsDefaultPort ? (scheme == "https" ? 443 : 80) : primary.Port);
            scheme = rules.ForceHttps ? "https" : primary.Scheme;
        }
        if (rules.PreferredDomain == "remove" && host.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            host = host.Port is { } port ? new HostString(host.Host[4..], port) : new HostString(host.Host[4..]);
        else if (rules.PreferredDomain == "add" && !host.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && Uri.CheckHostName(host.Host) == UriHostNameType.Dns)
            host = host.Port is { } port ? new HostString("www." + host.Host, port) : new HostString("www." + host.Host);
        var canonical = scheme + "://" + host + suffix;
        if (!SameUrl(http, canonical))
            return canonical;
        foreach (var pattern in rules.OldPermalinks)
        {
            var expression = Regex.Escape(pattern);
            foreach (var (token, replacement) in PermalinkTokens)
                expression = expression.Replace(Regex.Escape(token), replacement, StringComparison.Ordinal);
            var match = Regex.Match(request.Path.Value ?? "/", "^" + expression.TrimEnd('/') + "/?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            if (!match.Success)
                continue;
            var query = new ContentQuery { Types = ["post"], Statuses = [ContentStatus.Published], VisitorVisibility = true, PageSize = 2 };
            if (long.TryParse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                query = query with { Ids = [id] };
            else if (match.Groups["slug"].Success)
                query = query with { Slug = Uri.UnescapeDataString(match.Groups["slug"].Value) };
            else
                continue;
            var found = await contents.QueryAsync(query, ct);
            if (found.Items.Count == 1 && router.PermalinkFor(found.Items[0]) is { } target && !SameUrl(http, target + request.QueryString))
                return target + request.QueryString;
        }
        return null;
    }

    public static IPAddress? ClientIp(HttpContext http, RedirectionSettings settings)
    {
        var address = http.Connection.RemoteIpAddress;
        if (address is null)
            return null;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (settings.IpSource == "REMOTE_ADDR" || !settings.TrustedProxies.Any(range => IpRanges.Contains(range, address)))
            return address;
        var candidates = http.Request.Headers[settings.IpSource].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var index = candidates.Length - 1; index >= 0; index--)
        {
            if (!IPAddress.TryParse(candidates[index], out var candidate))
                return address;
            address = candidate.IsIPv4MappedToIPv6 ? candidate.MapToIPv4() : candidate;
            if (!settings.TrustedProxies.Any(range => IpRanges.Contains(range, address)))
                break;
        }
        return address;
    }

    private static string Anonymize(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, bytes.Length == 4 ? 3 : 8, bytes.Length == 4 ? 1 : 8);
        return new IPAddress(bytes).ToString();
    }

    public static bool SensitiveHeader(string name) => name.Contains("authorization", StringComparison.OrdinalIgnoreCase) || name.Contains("cookie", StringComparison.OrdinalIgnoreCase)
        || name.Contains("token", StringComparison.OrdinalIgnoreCase) || name.Contains("secret", StringComparison.OrdinalIgnoreCase) || name.Contains("key", StringComparison.OrdinalIgnoreCase);
    private static string Limit(string value, int length) => value.Length <= length ? value : value[..length];
    private static Uri Absolute(HttpContext http, string target) => new(new Uri(http.Request.Scheme + "://" + http.Request.Host + "/"), target);
    private static bool SameUrl(HttpContext http, string target) => Uri.Compare(Absolute(http, target), Absolute(http, http.Request.PathBase + http.Request.Path + http.Request.QueryString), UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.SafeUnescaped, StringComparison.Ordinal) == 0;

    private static readonly (string Token, string Pattern)[] PermalinkTokens =
    [
        ("%postname%", "(?<slug>[^/]+)"), ("{slug}", "(?<slug>[^/]+)"), ("%post_id%", "(?<id>[0-9]+)"), ("{id}", "(?<id>[0-9]+)"),
        ("%year%", "[0-9]{4}"), ("{year}", "[0-9]{4}"), ("%monthnum%", "[0-9]{1,2}"), ("{month}", "[0-9]{1,2}"),
        ("%day%", "[0-9]{1,2}"), ("{day}", "[0-9]{1,2}"), ("%category%", ".+?"), ("%author%", "[^/]+"),
    ];

    private sealed class DecisionResult(RedirectionRuntime runtime, RedirectDecision decision) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => runtime.ExecuteAsync(httpContext, decision);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "重定向规则 {RuleId} 的正则匹配超时，跳过此规则")]
    private static partial void RegexTimeout(ILogger logger, long ruleId);
    [LoggerMessage(Level = LogLevel.Warning, Message = "重定向规则 {RuleId} 展开后目标无效，跳过此规则")]
    private static partial void InvalidTarget(ILogger logger, long ruleId);
    [LoggerMessage(Level = LogLevel.Warning, Message = "重定向响应已完成，但日志或统计写入失败")]
    private static partial void LoggingFailed(ILogger logger, Exception exception);
}
