using System.Globalization;
using System.Net;
using Microsoft.Extensions.Localization;

namespace NetPress.Plugins.AntiSpam;

/// <summary>Akismet 网络、超时或 429/5xx 暂时性故障异常（后台任务捕获后包装为 <c>JobRetryException</c>）。</summary>
internal sealed class AkismetTransientException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Akismet <c>verify-key</c> 结果。</summary>
internal sealed record AkismetKeyCheckResult(bool Valid, string Status, string Message);

/// <summary>Akismet <c>comment-check</c> 判定结果。</summary>
internal sealed record AkismetCheckResult
{
    public bool Succeeded { get; init; }
    public bool IsSpam { get; init; }
    public bool DiscardRecommended { get; init; }
    public int? RecheckAfterSeconds { get; init; }
    public string? Guid { get; init; }
    public bool InvalidKey { get; init; }
    public bool TransientFailure { get; init; }
    public string? Error { get; init; }
}

/// <summary>Akismet HTTP 发送响应抽象。</summary>
internal sealed record AkismetHttpResponse(
    int StatusCode,
    string Body,
    string? ProTip,
    string? Guid,
    string? RecheckAfter,
    string? DebugHelp);

/// <summary>可替换的 Akismet HTTP 发送接口（生产走短超时 HttpClient，测试可注入桩实现）。</summary>
internal interface IAkismetHttpSender
{
    Task<AkismetHttpResponse> PostFormAsync(
        Uri endpoint,
        IReadOnlyList<KeyValuePair<string, string>> formFields,
        CancellationToken cancellationToken = default);
}

/// <summary>默认 Akismet HTTPS 客户端（3 秒严格超时、合规 User-Agent）。</summary>
internal sealed class DefaultAkismetHttpSender : IAkismetHttpSender, IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);
    private readonly HttpClient _http;

    public DefaultAkismetHttpSender()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false,
            ConnectTimeout = RequestTimeout,
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = RequestTimeout,
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "NetPress/1.0 | AntiSpam/1.0");
    }

    public async Task<AkismetHttpResponse> PostFormAsync(
        Uri endpoint,
        IReadOnlyList<KeyValuePair<string, string>> formFields,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        return new AkismetHttpResponse(
            (int)response.StatusCode,
            body,
            ReadHeader(response, "X-akismet-pro-tip"),
            ReadHeader(response, "X-akismet-guid"),
            ReadHeader(response, "X-akismet-recheck-after"),
            ReadHeader(response, "X-akismet-debug-help"));
    }

    public void Dispose() => _http.Dispose();

    private static string? ReadHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault()?.Trim() : null;
}

/// <summary>Akismet v1.1 官方协议客户端（verify-key / comment-check / submit-spam / submit-ham）。</summary>
internal sealed class AkismetClient(IAkismetHttpSender sender, AntiSpamSettingsStore settingsStore, IStringLocalizerFactory? localizers = null)
{
    private readonly IStringLocalizer? _localizer = localizers?.Create(AntiSpamIds.Plugin, "");

    /// <summary>验证 Akismet API Key 是否有效。</summary>
    public async Task<AkismetKeyCheckResult> VerifyKeyAsync(string apiKey, string blogUrl, CancellationToken cancellationToken = default)
    {
        var key = (apiKey ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            return new AkismetKeyCheckResult(false, "unconfigured", L("Akismet API key is empty."));
        }

        var endpoint = BuildEndpoint(apiKey: null, "/1.1/verify-key");
        var form = new List<KeyValuePair<string, string>>
        {
            new("key", key),
            new("blog", NormalizeBlogUrl(blogUrl)),
        };

        try
        {
            var resp = await sender.PostFormAsync(endpoint, form, cancellationToken);
            if (resp.StatusCode == (int)HttpStatusCode.OK && string.Equals(resp.Body, "valid", StringComparison.OrdinalIgnoreCase))
            {
                return new AkismetKeyCheckResult(true, "valid", L("Akismet API key verified."));
            }

            if (resp.StatusCode == (int)HttpStatusCode.OK && string.Equals(resp.Body, "invalid", StringComparison.OrdinalIgnoreCase))
            {
                var detail = string.IsNullOrWhiteSpace(resp.DebugHelp) ? L("Akismet rejected the API key.") : resp.DebugHelp!;
                return new AkismetKeyCheckResult(false, "invalid", detail);
            }

            return new AkismetKeyCheckResult(false, "error", L("Unexpected Akismet response ({0}): {1}", resp.StatusCode, resp.DebugHelp ?? resp.Body));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            return new AkismetKeyCheckResult(false, "error", L("Unable to reach Akismet: {0}", ex.Message));
        }
    }

    /// <summary>调用 Akismet <c>comment-check</c> 判定单条评论。</summary>
    public async Task<AkismetCheckResult> CheckCommentAsync(
        string apiKey,
        AntiSpamRequestSnapshot snapshot,
        bool isTest,
        string? recheckReason = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var key = (apiKey ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            return new AkismetCheckResult { Succeeded = false, InvalidKey = true, Error = L("Akismet API key is not configured.") };
        }

        if (string.IsNullOrWhiteSpace(snapshot.UserIp))
        {
            return new AkismetCheckResult { Succeeded = false, Error = L("Client IP address is unavailable for Akismet check.") };
        }

        var endpoint = BuildEndpoint(key, "/1.1/comment-check");
        var form = BuildCommentFields(key, snapshot, isTest, recheckReason);

        try
        {
            var resp = await sender.PostFormAsync(endpoint, form, cancellationToken);
            if (resp.StatusCode == (int)HttpStatusCode.OK)
            {
                if (string.Equals(resp.Body, "true", StringComparison.OrdinalIgnoreCase))
                {
                    var discard = string.Equals(resp.ProTip, "discard", StringComparison.OrdinalIgnoreCase);
                    return new AkismetCheckResult
                    {
                        Succeeded = true,
                        IsSpam = true,
                        DiscardRecommended = discard,
                        Guid = resp.Guid,
                    };
                }

                if (string.Equals(resp.Body, "false", StringComparison.OrdinalIgnoreCase))
                {
                    int? recheckSeconds = null;
                    if (!string.IsNullOrWhiteSpace(resp.RecheckAfter)
                        && int.TryParse(resp.RecheckAfter, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        && parsed is > 0 and <= 86400)
                    {
                        recheckSeconds = parsed;
                    }

                    return new AkismetCheckResult
                    {
                        Succeeded = true,
                        IsSpam = false,
                        RecheckAfterSeconds = recheckSeconds,
                        Guid = resp.Guid,
                    };
                }

                if (string.Equals(resp.Body, "invalid", StringComparison.OrdinalIgnoreCase))
                {
                    return new AkismetCheckResult
                    {
                        Succeeded = false,
                        InvalidKey = true,
                        Error = string.IsNullOrWhiteSpace(resp.DebugHelp) ? L("Akismet returned invalid.") : resp.DebugHelp,
                    };
                }

                return new AkismetCheckResult
                {
                    Succeeded = false,
                    TransientFailure = true,
                    Error = $"Unexpected Akismet body: {resp.Body}",
                };
            }

            var transient = resp.StatusCode is 429 or >= 500;
            return new AkismetCheckResult
            {
                Succeeded = false,
                TransientFailure = transient,
                InvalidKey = resp.StatusCode is 401 or 403,
                Error = $"Akismet HTTP {resp.StatusCode}: {resp.DebugHelp ?? resp.Body}",
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            return new AkismetCheckResult
            {
                Succeeded = false,
                TransientFailure = true,
                Error = $"Akismet request failed: {ex.Message}",
            };
        }
    }

    /// <summary>向 Akismet 上报人工纠偏样本（<c>submit-spam</c> 或 <c>submit-ham</c>）。</summary>
    public async Task<bool> SubmitFeedbackAsync(
        string apiKey,
        AntiSpamRequestSnapshot snapshot,
        bool isSpam,
        bool isTest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var key = (apiKey ?? string.Empty).Trim();
        if (key.Length == 0 || string.IsNullOrWhiteSpace(snapshot.UserIp))
        {
            return false;
        }

        var path = isSpam ? "/1.1/submit-spam" : "/1.1/submit-ham";
        var endpoint = BuildEndpoint(key, path);
        var form = BuildCommentFields(key, snapshot, isTest, recheckReason: null);

        try
        {
            var resp = await sender.PostFormAsync(endpoint, form, cancellationToken);
            if (resp.StatusCode == (int)HttpStatusCode.OK)
            {
                if (string.Equals(resp.Body, "invalid", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                // Akismet 反馈成功时返回致谢文本（如 "Thanks for making the web a better place."）。
                return resp.Body.Length > 0;
            }

            if (resp.StatusCode is 429 or >= 500)
            {
                throw new AkismetTransientException($"Akismet feedback HTTP {resp.StatusCode}: {resp.DebugHelp ?? resp.Body}");
            }

            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            throw new AkismetTransientException($"Akismet feedback request failed: {ex.Message}", ex);
        }
    }

    private Uri BuildEndpoint(string? apiKey, string relativePath)
    {
        var customBase = settingsStore.DeploymentEndpointOverride;
        if (!string.IsNullOrWhiteSpace(customBase) && Uri.TryCreate(customBase.TrimEnd('/') + relativePath, UriKind.Absolute, out var customUri))
        {
            return customUri;
        }

        var host = string.IsNullOrWhiteSpace(apiKey) ? "rest.akismet.com" : $"{apiKey}.rest.akismet.com";
        return new Uri($"https://{host}{relativePath}", UriKind.Absolute);
    }

    private static List<KeyValuePair<string, string>> BuildCommentFields(
        string apiKey,
        AntiSpamRequestSnapshot snapshot,
        bool isTest,
        string? recheckReason)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("api_key", apiKey),
            new("blog", NormalizeBlogUrl(snapshot.Blog)),
            new("user_ip", snapshot.UserIp ?? ""),
            new("comment_type", string.IsNullOrWhiteSpace(snapshot.CommentType) ? "comment" : snapshot.CommentType),
            new("comment_author", snapshot.AuthorName),
            new("comment_content", snapshot.Content),
            new("blog_charset", "UTF-8"),
        };

        if (!string.IsNullOrWhiteSpace(snapshot.UserAgent))
        {
            fields.Add(new("user_agent", snapshot.UserAgent));
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Referrer))
        {
            fields.Add(new("referrer", snapshot.Referrer));
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Permalink))
        {
            fields.Add(new("permalink", snapshot.Permalink));
        }

        if (!string.IsNullOrWhiteSpace(snapshot.AuthorEmail))
        {
            fields.Add(new("comment_author_email", snapshot.AuthorEmail));
        }

        if (!string.IsNullOrWhiteSpace(snapshot.AuthorUrl))
        {
            fields.Add(new("comment_author_url", snapshot.AuthorUrl));
        }

        if (snapshot.CommentDateUtc is { } commentAt)
        {
            fields.Add(new("comment_date_gmt", commentAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
        }

        if (snapshot.PostModifiedUtc is { } postAt)
        {
            fields.Add(new("comment_post_modified_gmt", postAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
        }

        if (!string.IsNullOrWhiteSpace(snapshot.BlogLang))
        {
            fields.Add(new("blog_lang", snapshot.BlogLang));
        }

        if (!string.IsNullOrWhiteSpace(recheckReason))
        {
            fields.Add(new("recheck_reason", recheckReason));
        }

        if (isTest)
        {
            fields.Add(new("is_test", "1"));
        }

        return fields;
    }

    private static string NormalizeBlogUrl(string blogUrl)
    {
        var trimmed = (blogUrl ?? string.Empty).Trim();
        return trimmed.Length == 0 ? "https://localhost/" : trimmed;
    }

    private string L(string key, params object[] args)
    {
        if (_localizer is not null)
        {
            return args.Length == 0 ? _localizer[key].Value : _localizer[key, args].Value;
        }

        return args.Length == 0 ? key : string.Format(CultureInfo.InvariantCulture, key, args);
    }
}
