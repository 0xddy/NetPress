using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Search;

namespace NetPress.Plugins.Meilisearch;

/// <summary>Meilisearch 底层 HTTP 请求抽象（便于单元测试与集成测试隔离真实网络）。</summary>
public interface IMeilisearchHttpSender
{
    /// <summary>发送 HTTP 请求并返回状态码与响应正文。</summary>
    /// <param name="request">HTTP 请求消息。</param>
    /// <param name="timeout">单次请求超时时间。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>响应封装。</returns>
    Task<MeilisearchHttpResponse> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>精简 HTTP 响应封装。</summary>
/// <param name="StatusCode">HTTP 状态码。</param>
/// <param name="Body">响应正文文本。</param>
public sealed record MeilisearchHttpResponse(HttpStatusCode StatusCode, string Body);

/// <summary>默认 Meilisearch HTTP 客户端：禁重定向/Cookie/代理防止凭据泄露，使用长连接池与单请求超时。</summary>
public sealed class DefaultMeilisearchHttpSender : IMeilisearchHttpSender, IDisposable
{
    private readonly HttpClient _client;
    private readonly IStringLocalizer? _localizer;

    /// <summary>创建客户端。</summary>
    /// <param name="localizers">可选本地化工厂。</param>
    public DefaultMeilisearchHttpSender(IStringLocalizerFactory? localizers = null)
    {
        _localizer = localizers?.Create(MeilisearchPlugin.Id, "");
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };
        _client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("NetPress-Meilisearch/1.0");
    }

    /// <inheritdoc />
    public async Task<MeilisearchHttpResponse> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token);
            var body = await response.Content.ReadAsStringAsync(cts.Token);
            return new MeilisearchHttpResponse(response.StatusCode, body);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            const string key = "Meilisearch 请求超时（超过 {0} 秒）。";
            var seconds = timeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);
            var message = _localizer is not null ? _localizer[key, seconds].Value : string.Format(CultureInfo.InvariantCulture, key, seconds);
            throw new TimeoutException(message, ex);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}

/// <summary>Meilisearch HTTP REST API v1 客户端封装（源生成 JSON，零外部 NuGet 依赖）。</summary>
internal sealed class MeilisearchApiClient(IMeilisearchHttpSender sender, TimeProvider timeProvider, IStringLocalizerFactory? localizers = null)
{
    private readonly IStringLocalizer? _localizer = localizers?.Create(MeilisearchPlugin.Id, "");
    private static readonly string[] SearchableAttributes = ["title", "terms", "excerpt", "body", "authorName", "extraText"];
    private static readonly string[] FilterableAttributes = ["id", "type", "status", "locale", "authorId", "termIds", "isProtected", "sticky", "publishedAt", "createdAt"];
    private static readonly string[] SortableAttributes = ["publishedAt", "updatedAt", "createdAt", "sticky", "id"];
    private static readonly string[] DisplayedAttributes = ["id", "type", "title", "slug", "excerpt", "body", "isProtected"];

    internal Task EnsureIndexSettingsAsync(MeilisearchConfiguration config, string? apiKey, CancellationToken cancellationToken) =>
        EnsureIndexSettingsAsync(config, apiKey, config.IndexUid, cancellationToken);

    internal async Task EnsureIndexSettingsAsync(MeilisearchConfiguration config, string? apiKey, string indexUid, CancellationToken cancellationToken)
    {
        var payload = new MeilisearchIndexSettingsPayload
        {
            SearchableAttributes = SearchableAttributes,
            FilterableAttributes = FilterableAttributes,
            SortableAttributes = SortableAttributes,
            DisplayedAttributes = DisplayedAttributes,
        };
        var url = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(indexUid)}/settings";
        var response = await SendJsonAsync(HttpMethod.Patch, url, apiKey, JsonSerializer.Serialize(payload, MeilisearchJson.Default.MeilisearchIndexSettingsPayload), TimeoutOf(config), cancellationToken);
        EnsureSuccess(response, L("Failed to sync Meilisearch index settings"));
        await WaitForEnqueuedTaskAsync(config, apiKey, response, L("Syncing Meilisearch index settings"), cancellationToken);
    }

    internal async Task EnsureIndexExistsAsync(MeilisearchConfiguration config, string? apiKey, string indexUid, CancellationToken cancellationToken)
    {
        var payload = new MeilisearchCreateIndexPayload { Uid = indexUid, PrimaryKey = "id" };
        var url = $"{config.Endpoint}/indexes";
        var response = await SendJsonAsync(HttpMethod.Post, url, apiKey, JsonSerializer.Serialize(payload, MeilisearchJson.Default.MeilisearchCreateIndexPayload), TimeoutOf(config), cancellationToken);
        EnsureSuccess(response, L("Failed to create Meilisearch index"));
        await WaitForEnqueuedTaskAsync(config, apiKey, response, L("Creating Meilisearch index"), cancellationToken, ignoreAlreadyExists: true);
    }

    internal Task IndexDocumentsAsync(MeilisearchConfiguration config, string? apiKey, IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken) =>
        IndexDocumentsAsync(config, apiKey, config.IndexUid, documents, cancellationToken);

    internal async Task IndexDocumentsAsync(MeilisearchConfiguration config, string? apiKey, string indexUid, IReadOnlyList<SearchDocument> documents, CancellationToken cancellationToken)
    {
        var records = documents.Select(ToWireDocument).ToArray();
        var url = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(indexUid)}/documents?primaryKey=id";
        var json = JsonSerializer.Serialize(records, MeilisearchJson.Default.MeilisearchWireDocumentArray);
        var response = await SendJsonAsync(HttpMethod.Post, url, apiKey, json, TimeoutOf(config), cancellationToken);
        EnsureSuccess(response, L("Failed to index Meilisearch documents"));
        await WaitForEnqueuedTaskAsync(config, apiKey, response, L("Indexing Meilisearch documents"), cancellationToken);
    }

    internal async Task DeleteDocumentsAsync(MeilisearchConfiguration config, string? apiKey, IReadOnlyList<long> contentIds, CancellationToken cancellationToken)
    {
        var url = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(config.IndexUid)}/documents/delete-batch";
        var json = JsonSerializer.Serialize(contentIds.ToArray(), MeilisearchJson.Default.Int64Array);
        var response = await SendJsonAsync(HttpMethod.Post, url, apiKey, json, TimeoutOf(config), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        EnsureSuccess(response, L("Failed to delete Meilisearch documents"));
        await WaitForEnqueuedTaskAsync(config, apiKey, response, L("Deleting Meilisearch documents"), cancellationToken);
    }

    internal async Task ClearDocumentsAsync(MeilisearchConfiguration config, string? apiKey, CancellationToken cancellationToken)
    {
        var url = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(config.IndexUid)}/documents";
        var response = await SendJsonAsync(HttpMethod.Delete, url, apiKey, null, TimeoutOf(config), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        EnsureSuccess(response, L("Failed to clear Meilisearch index"));
        await WaitForEnqueuedTaskAsync(config, apiKey, response, L("Clearing Meilisearch index"), cancellationToken);
    }

    internal async Task SwapIndexesAsync(MeilisearchConfiguration config, string? apiKey, string stagingUid, string liveUid, CancellationToken cancellationToken)
    {
        var payload = new[] { new MeilisearchSwapIndexesItem { Indexes = [stagingUid, liveUid] } };
        var url = $"{config.Endpoint}/swap-indexes";
        var json = JsonSerializer.Serialize(payload, MeilisearchJson.Default.MeilisearchSwapIndexesItemArray);
        var response = await SendJsonAsync(HttpMethod.Post, url, apiKey, json, TimeoutOf(config), cancellationToken);
        EnsureSuccess(response, L("Failed to swap Meilisearch indexes"));
        await WaitForEnqueuedTaskAsync(config, apiKey, response, L("Swapping Meilisearch indexes"), cancellationToken);
    }

    internal async Task DeleteIndexAsync(MeilisearchConfiguration config, string? apiKey, string indexUid, CancellationToken cancellationToken)
    {
        var url = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(indexUid)}";
        var response = await SendJsonAsync(HttpMethod.Delete, url, apiKey, null, TimeoutOf(config), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        EnsureSuccess(response, L("Failed to delete temporary Meilisearch index"));
        await WaitForEnqueuedTaskAsync(config, apiKey, response, L("Deleting temporary Meilisearch index"), cancellationToken);
    }

    internal async Task<SearchResult> SearchAsync(MeilisearchConfiguration config, string? apiKey, SearchRequest request, CancellationToken cancellationToken)
    {
        var page = Math.Max(request.Page, 1);
        var size = Math.Clamp(request.PageSize, 1, ContentQuery.MaxPageSize);
        var offset = Math.Max(request.Offset, 0);
        var skip = checked((page - 1) * size + offset);

        var body = new MeilisearchSearchPayload
        {
            Q = request.Query,
            Filter = BuildFilterExpression(request),
            Sort = BuildSort(request),
            Limit = size,
            Offset = skip,
            ShowRankingScore = true,
            AttributesToCrop = request.IncludeSnippets ? ["body:40", "excerpt:40"] : null,
            CropMarker = request.IncludeSnippets ? "…" : null,
        };

        var url = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(config.IndexUid)}/search";
        var json = JsonSerializer.Serialize(body, MeilisearchJson.Default.MeilisearchSearchPayload);
        var response = await SendJsonAsync(HttpMethod.Post, url, apiKey, json, TimeoutOf(config), cancellationToken);
        // 索引尚未初始化（404 index_not_found）不伪装成正常 0 命中，而是抛出异常交由 ContentStore 优雅降级至本地数据库。
        EnsureSuccess(response, L("Meilisearch search request failed"));
        var parsed = JsonSerializer.Deserialize(response.Body, MeilisearchJson.Default.MeilisearchSearchResponse)
            ?? new MeilisearchSearchResponse();
        var rawTotal = parsed.TotalHits ?? parsed.EstimatedTotalHits ?? parsed.Hits.Count;
        var total = Math.Max(rawTotal - offset, 0);
        var isEstimated = parsed.TotalHits is null && parsed.EstimatedTotalHits is not null;

        var hits = new List<SearchDocumentHit>(parsed.Hits.Count);
        foreach (var item in parsed.Hits)
        {
            string? snippet = null;
            if (request.IncludeSnippets && !item.IsProtected)
            {
                snippet = !string.IsNullOrWhiteSpace(item.Formatted?.Body)
                    ? item.Formatted.Body
                    : !string.IsNullOrWhiteSpace(item.Formatted?.Excerpt)
                        ? item.Formatted.Excerpt
                        : item.Excerpt;
            }

            hits.Add(new SearchDocumentHit(item.Id, item.RankingScore ?? 0d, snippet));
        }

        return new SearchResult(hits, total, page, size, MeilisearchSearchProvider.ProviderName)
        {
            IsTotalEstimated = isEstimated,
        };
    }

    internal async Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(MeilisearchConfiguration config, string? apiKey, SearchSuggestRequest request, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(request.Limit, 1, 50);
        var clauses = new List<string> { "status = \"published\"" };
        if (request.Types.Count > 0)
        {
            clauses.Add("type IN [" + string.Join(", ", request.Types.Select(QuoteFilterString)) + "]");
        }

        var body = new MeilisearchSearchPayload
        {
            Q = request.Query,
            Filter = string.Join(" AND ", clauses),
            AttributesToSearchOn = ["title"],
            Limit = limit,
            Offset = 0,
        };

        var url = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(config.IndexUid)}/search";
        var json = JsonSerializer.Serialize(body, MeilisearchJson.Default.MeilisearchSearchPayload);
        var response = await SendJsonAsync(HttpMethod.Post, url, apiKey, json, TimeoutOf(config), cancellationToken);
        EnsureSuccess(response, L("Meilisearch suggestion request failed"));
        var parsed = JsonSerializer.Deserialize(response.Body, MeilisearchJson.Default.MeilisearchSearchResponse);
        if (parsed is null || parsed.Hits.Count == 0)
        {
            return [];
        }

        return [.. parsed.Hits.Select(static h => new SearchSuggestion(h.Id, h.Type ?? "post", h.Title ?? "", h.Slug ?? ""))];
    }

    internal async Task<MeilisearchTestView> CheckHealthAsync(MeilisearchConfiguration config, string? apiKey, CancellationToken cancellationToken, Action? onBeforeSend = null)
    {
        var timeout = TimeoutOf(config);
        var healthResponse = await SendJsonAsync(HttpMethod.Get, $"{config.Endpoint}/health", apiKey, null, timeout, cancellationToken, onBeforeSend);
        if ((int)healthResponse.StatusCode < 200 || (int)healthResponse.StatusCode >= 300)
        {
            return new MeilisearchTestView
            {
                Healthy = false,
                Message = L("HTTP {0}: {1}", (int)healthResponse.StatusCode, TrimError(healthResponse.Body)),
            };
        }

        var health = JsonSerializer.Deserialize(healthResponse.Body, MeilisearchJson.Default.MeilisearchHealthResponse);
        var status = string.IsNullOrWhiteSpace(health?.Status) ? L("unknown") : health.Status;
        if (!string.Equals(status, "available", StringComparison.OrdinalIgnoreCase))
        {
            return new MeilisearchTestView
            {
                Healthy = false,
                Status = status,
                Message = L("Meilisearch status: {0}", status),
            };
        }

        long? count = null;
        var statsUrl = $"{config.Endpoint}/indexes/{Uri.EscapeDataString(config.IndexUid)}/stats";
        var statsResponse = await SendJsonAsync(HttpMethod.Get, statsUrl, apiKey, null, timeout, cancellationToken, onBeforeSend);
        if (statsResponse.StatusCode == HttpStatusCode.OK)
        {
            var stats = JsonSerializer.Deserialize(statsResponse.Body, MeilisearchJson.Default.MeilisearchStatsResponse);
            count = stats?.NumberOfDocuments;
        }
        else if (statsResponse.StatusCode == HttpStatusCode.NotFound)
        {
            count = 0;
        }
        else
        {
            return new MeilisearchTestView
            {
                Healthy = false,
                Status = status,
                Message = L("Index stats HTTP {0}: {1}", (int)statsResponse.StatusCode, TrimError(statsResponse.Body)),
            };
        }

        return new MeilisearchTestView
        {
            Healthy = true,
            Status = status,
            DocumentCount = count,
        };
    }

    private string L(string key, params object[] args)
    {
        if (_localizer is not null)
        {
            return args.Length == 0 ? _localizer[key].Value : _localizer[key, args].Value;
        }

        return args.Length == 0 ? key : string.Format(CultureInfo.InvariantCulture, key, args);
    }

    private async Task<MeilisearchHttpResponse> SendJsonAsync(
        HttpMethod method,
        string url,
        string? apiKey,
        string? jsonBody,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Action? onBeforeSend = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        onBeforeSend?.Invoke();
        return await sender.SendAsync(request, timeout, cancellationToken);
    }

    private static MeilisearchWireDocument ToWireDocument(SearchDocument doc) => new()
    {
        Id = doc.ContentId,
        Type = doc.Type,
        Status = doc.Status,
        Locale = doc.Locale,
        Slug = doc.Slug,
        Title = doc.Title,
        Excerpt = doc.IsProtected ? null : doc.Excerpt,
        Body = doc.IsProtected ? "" : doc.Body,
        Terms = [.. doc.TermNames],
        TermIds = [.. doc.TermIds],
        AuthorId = doc.AuthorId,
        AuthorName = doc.AuthorName,
        IsProtected = doc.IsProtected,
        Sticky = doc.Sticky,
        PublishedAt = (doc.PublishedAt ?? doc.CreatedAt).ToUnixTimeSeconds(),
        CreatedAt = (doc.CreatedAt == default ? doc.UpdatedAt : doc.CreatedAt).ToUnixTimeSeconds(),
        UpdatedAt = doc.UpdatedAt.ToUnixTimeSeconds(),
        ExtraText = doc.IsProtected || doc.ExtraText.Count == 0 ? "" : string.Join(' ', doc.ExtraText.Values),
    };

    internal static string? BuildFilterExpression(SearchRequest request)
    {
        var clauses = new List<string>();

        if (request.Types.Count == 1)
        {
            clauses.Add($"type = {QuoteFilterString(request.Types[0])}");
        }
        else if (request.Types.Count > 1)
        {
            clauses.Add("type IN [" + string.Join(", ", request.Types.Select(QuoteFilterString)) + "]");
        }

        if (request.Visibility is { } visibility)
        {
            var privateBranches = new List<string>();
            if (visibility.PrivateTypes.Count > 0)
            {
                privateBranches.Add("type IN [" + string.Join(", ", visibility.PrivateTypes.Select(QuoteFilterString)) + "]");
            }

            if (visibility.PublicTypes.Count > 0)
            {
                privateBranches.Add($"(authorId = {visibility.UserId.ToString(CultureInfo.InvariantCulture)} AND type IN [{string.Join(", ", visibility.PublicTypes.Select(QuoteFilterString))}])");
            }

            clauses.Add(privateBranches.Count == 0
                ? "status = \"published\""
                : $"(status = \"published\" OR (status = \"private\" AND ({string.Join(" OR ", privateBranches)})))");
        }
        else if (request.Statuses.Count == 1)
        {
            clauses.Add($"status = {QuoteFilterString(request.Statuses[0])}");
        }
        else if (request.Statuses.Count > 1)
        {
            clauses.Add("status IN [" + string.Join(", ", request.Statuses.Select(QuoteFilterString)) + "]");
        }
        else
        {
            clauses.Add("status = \"published\"");
        }

        if (request.ExcludeProtected)
        {
            clauses.Add("isProtected = false");
        }

        if (request.ExcludeIds.Count > 0)
        {
            clauses.Add("id NOT IN [" + string.Join(", ", request.ExcludeIds.Select(static id => id.ToString(CultureInfo.InvariantCulture))) + "]");
        }

        if (request.AuthorIds.Count == 1)
        {
            clauses.Add($"authorId = {request.AuthorIds[0].ToString(CultureInfo.InvariantCulture)}");
        }
        else if (request.AuthorIds.Count > 1)
        {
            clauses.Add("authorId IN [" + string.Join(", ", request.AuthorIds.Select(static id => id.ToString(CultureInfo.InvariantCulture))) + "]");
        }

        if (request.ExcludeAuthorIds.Count > 0)
        {
            clauses.Add("authorId NOT IN [" + string.Join(", ", request.ExcludeAuthorIds.Select(static id => id.ToString(CultureInfo.InvariantCulture))) + "]");
        }

        if (!string.IsNullOrWhiteSpace(request.Locale))
        {
            clauses.Add($"locale = {QuoteFilterString(request.Locale)}");
        }

        if (request.PublishedFrom is { } from)
        {
            clauses.Add($"publishedAt >= {from.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}");
        }

        if (request.PublishedUntil is { } until)
        {
            clauses.Add($"publishedAt < {until.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}");
        }

        foreach (var group in request.RequiredTermGroups)
        {
            if (group.Count == 0)
            {
                clauses.Add("id = -1");
            }
            else
            {
                clauses.Add("termIds IN [" + string.Join(", ", group.Select(static id => id.ToString(CultureInfo.InvariantCulture))) + "]");
            }
        }

        if (request.ExcludedTermIds.Count > 0)
        {
            clauses.Add("termIds NOT IN [" + string.Join(", ", request.ExcludedTermIds.Select(static id => id.ToString(CultureInfo.InvariantCulture))) + "]");
        }

        return clauses.Count == 0 ? null : string.Join(" AND ", clauses);
    }

    private static string[]? BuildSort(SearchRequest request)
    {
        var list = new List<string>(3);
        if (request.StickyFirst)
        {
            list.Add("sticky:desc");
        }

        switch (request.Order)
        {
            case SearchSortOrder.PublishedDescending:
                list.Add("publishedAt:desc");
                list.Add("id:desc");
                break;
            case SearchSortOrder.PublishedAscending:
                list.Add("publishedAt:asc");
                list.Add("id:asc");
                break;
            case SearchSortOrder.UpdatedDescending:
                list.Add("updatedAt:desc");
                list.Add("id:desc");
                break;
            case SearchSortOrder.UpdatedAscending:
                list.Add("updatedAt:asc");
                list.Add("id:asc");
                break;
        }

        return list.Count == 0 ? null : [.. list];
    }

    private static string QuoteFilterString(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static TimeSpan TimeoutOf(MeilisearchConfiguration config) =>
        TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds <= 0 ? 5 : config.TimeoutSeconds, 1, 30));

    private void EnsureSuccess(MeilisearchHttpResponse response, string prefix)
    {
        if ((int)response.StatusCode is >= 200 and < 300)
        {
            return;
        }

        throw new HttpRequestException(L("{0} (HTTP {1}): {2}", prefix, (int)response.StatusCode, TrimError(response.Body)), null, response.StatusCode);
    }

    private static readonly int[] TaskPollDelaysMs = [20, 50, 100, 250, 500];

    private async Task WaitForEnqueuedTaskAsync(
        MeilisearchConfiguration config,
        string? apiKey,
        MeilisearchHttpResponse enqueueResponse,
        string operationName,
        CancellationToken cancellationToken,
        bool ignoreAlreadyExists = false)
    {
        if (enqueueResponse.StatusCode != HttpStatusCode.Accepted || string.IsNullOrWhiteSpace(enqueueResponse.Body))
        {
            return;
        }

        MeilisearchTaskEnqueueResponse? enqueued;
        try
        {
            enqueued = JsonSerializer.Deserialize(enqueueResponse.Body, MeilisearchJson.Default.MeilisearchTaskEnqueueResponse);
        }
        catch (JsonException)
        {
            return;
        }

        if (enqueued?.TaskUid is not { } taskUid)
        {
            return;
        }

        var singleTimeout = TimeoutOf(config);
        var totalDeadline = TimeSpan.FromSeconds(Math.Max(singleTimeout.TotalSeconds * 6, 30));
        var started = timeProvider.GetTimestamp();
        var taskUrl = $"{config.Endpoint}/tasks/{taskUid.ToString(CultureInfo.InvariantCulture)}";
        var attempt = 0;

        while (true)
        {
            var statusResponse = await SendJsonAsync(HttpMethod.Get, taskUrl, apiKey, null, singleTimeout, cancellationToken);
            EnsureSuccess(statusResponse, L("Failed to query Meilisearch task #{0} status", taskUid));
            var task = JsonSerializer.Deserialize(statusResponse.Body, MeilisearchJson.Default.MeilisearchTaskStatusResponse);
            var status = task?.Status;

            if (string.Equals(status, "succeeded", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "canceled", StringComparison.OrdinalIgnoreCase))
            {
                if (ignoreAlreadyExists && string.Equals(task?.Error?.Code, "index_already_exists", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var reason = task?.Error?.Message ?? status ?? L("unknown error");
                throw new HttpRequestException(L("{0} failed in Meilisearch remote task #{1}: {2}", operationName, taskUid, reason));
            }

            if (timeProvider.GetElapsedTime(started) >= totalDeadline)
            {
                throw new TimeoutException(L("{0} timed out waiting for Meilisearch remote task #{1} (status: {2}).", operationName, taskUid, status ?? L("unknown")));
            }

            var delayMs = TaskPollDelaysMs[Math.Min(attempt, TaskPollDelaysMs.Length - 1)];
            attempt++;
            await Task.Delay(TimeSpan.FromMilliseconds(delayMs), timeProvider, cancellationToken);
        }
    }

    private string TrimError(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return L("empty response");
        }

        var trimmed = body.Trim();
        return trimmed.Length <= 300 ? trimmed : trimmed[..300];
    }
}

internal sealed class MeilisearchCreateIndexPayload
{
    public string Uid { get; set; } = "";

    public string PrimaryKey { get; set; } = "id";
}

internal sealed class MeilisearchSwapIndexesItem
{
    public string[] Indexes { get; set; } = [];
}

internal sealed class MeilisearchTaskEnqueueResponse
{
    public long? TaskUid { get; set; }

    public string? Status { get; set; }
}

internal sealed class MeilisearchTaskStatusResponse
{
    public long Uid { get; set; }

    public string? Status { get; set; }

    public MeilisearchTaskError? Error { get; set; }
}

internal sealed class MeilisearchTaskError
{
    public string? Message { get; set; }

    public string? Code { get; set; }
}

internal sealed class MeilisearchIndexSettingsPayload
{
    public string[] SearchableAttributes { get; set; } = [];

    public string[] FilterableAttributes { get; set; } = [];

    public string[] SortableAttributes { get; set; } = [];

    public string[] DisplayedAttributes { get; set; } = [];
}

internal sealed class MeilisearchWireDocument
{
    public long Id { get; set; }

    public string Type { get; set; } = "";

    public string Status { get; set; } = "";

    public string Locale { get; set; } = "";

    public string Slug { get; set; } = "";

    public string Title { get; set; } = "";

    public string? Excerpt { get; set; }

    public string Body { get; set; } = "";

    public string[] Terms { get; set; } = [];

    public long[] TermIds { get; set; } = [];

    public long? AuthorId { get; set; }

    public string? AuthorName { get; set; }

    public bool IsProtected { get; set; }

    public bool Sticky { get; set; }

    public long PublishedAt { get; set; }

    public long CreatedAt { get; set; }

    public long UpdatedAt { get; set; }

    public string ExtraText { get; set; } = "";
}

internal sealed class MeilisearchSearchPayload
{
    public string Q { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Filter { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Sort { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AttributesToSearchOn { get; set; }

    public int Limit { get; set; } = 10;

    public int Offset { get; set; }

    public bool ShowRankingScore { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AttributesToCrop { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CropMarker { get; set; }
}

internal sealed class MeilisearchSearchResponse
{
    public List<MeilisearchHitItem> Hits { get; set; } = [];

    public int? EstimatedTotalHits { get; set; }

    public int? TotalHits { get; set; }
}

internal sealed class MeilisearchHitItem
{
    public long Id { get; set; }

    public string? Type { get; set; }

    public string? Title { get; set; }

    public string? Slug { get; set; }

    public string? Excerpt { get; set; }

    public bool IsProtected { get; set; }

    [JsonPropertyName("_rankingScore")]
    public double? RankingScore { get; set; }

    [JsonPropertyName("_formatted")]
    public MeilisearchFormattedHit? Formatted { get; set; }
}

internal sealed class MeilisearchFormattedHit
{
    public string? Excerpt { get; set; }

    public string? Body { get; set; }
}

internal sealed class MeilisearchHealthResponse
{
    public string? Status { get; set; }
}

internal sealed class MeilisearchStatsResponse
{
    public long NumberOfDocuments { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(MeilisearchConfiguration))]
[JsonSerializable(typeof(MeilisearchSettingsEdit))]
[JsonSerializable(typeof(MeilisearchSettingsView))]
[JsonSerializable(typeof(MeilisearchRebuildView))]
[JsonSerializable(typeof(MeilisearchTestView))]
[JsonSerializable(typeof(MeilisearchIndexSettingsPayload))]
[JsonSerializable(typeof(MeilisearchCreateIndexPayload))]
[JsonSerializable(typeof(MeilisearchSwapIndexesItem[]))]
[JsonSerializable(typeof(MeilisearchTaskEnqueueResponse))]
[JsonSerializable(typeof(MeilisearchTaskStatusResponse))]
[JsonSerializable(typeof(MeilisearchWireDocument[]))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(MeilisearchSearchPayload))]
[JsonSerializable(typeof(MeilisearchSearchResponse))]
[JsonSerializable(typeof(MeilisearchHealthResponse))]
[JsonSerializable(typeof(MeilisearchStatsResponse))]
internal sealed partial class MeilisearchJson : JsonSerializerContext;
