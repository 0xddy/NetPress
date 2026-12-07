using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>后台汇总和元数据批量修改。每行沿用内容授权与版本检查。</summary>
internal sealed class SeoContentAdmin(SeoStore store, IContentStore contents, IContentTypeRegistry types, IPermalinkRouter router,
    ITaxonomyRegistry taxonomies, ITermStore terms, ICurrentUser current, IContentAuthorizer authorizer, ICapabilityChecker capabilities,
    SeoAssessmentStore assessments)
{
    private const int PageSize = 20;
    private static readonly string[] Statuses = [ContentStatus.Published, ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Private, ContentStatus.Scheduled];
    private static readonly string[] MetadataFilters = ["missing-title", "missing-description", "missing-social-title", "missing-social-description"];

    public async Task<JsonObject> DashboardAsync(string? type, string? taxonomy, long? termId, CancellationToken cancellationToken)
    {
        var settings = await store.GetAsync(cancellationToken);
        var availableTypes = types.All.Where(SeoToolsPlugin.IsManagedType).Select(static definition => definition.Name).ToArray();
        if (type is { Length: > 0 } && !availableTypes.Contains(type, StringComparer.Ordinal))
            throw new InvalidDataException("Select a public content type.");
        var query = new ContentQuery { Types = string.IsNullOrEmpty(type) ? availableTypes : [type], Statuses = [ContentStatus.Published] };
        var termOptions = new JsonArray();
        var scope = GetTaxonomy(taxonomy, query.Types, termId);
        if (scope is not null)
        {
            var options = await terms.QueryAsync(TermQuery.For(scope.Name) with { PageSize = 200 }, cancellationToken);
            foreach (var item in options.Items)
                termOptions.Add(new JsonObject { ["id"] = item.Id, ["name"] = item.Name });
            query = await FilterTermAsync(query, scope, termId, cancellationToken);
        }

        var published = 0;
        var cornerstone = 0;
        var optimised = 0;
        var needsAttention = 0;
        var unindexed = 0;
        var missingTitle = 0;
        var missingDescription = 0;
        if (query.Types.Count > 0)
        {
            await foreach (var content in ReadAsync(query, cancellationToken))
            {
                var rule = settings.ForType(content.Type);
                published++;
                if (content.Fields.GetBoolean(SeoFields.Cornerstone) == true)
                    cornerstone++;
                if (!SeoFields.Indexable(content.Fields, rule) || content.IsProtected)
                    unindexed++;
                if (SeoText.Plain(content.Fields.GetText(SeoFields.Title)) is null)
                    missingTitle++;
                if (MissingDescription(content, rule))
                    missingDescription++;
            }
            if (settings.Features.SeoAnalysis)
            {
                var scoredTypes = query.Types.Where(name => settings.ForType(name).Controls).ToArray();
                if (scoredTypes.Length > 0)
                {
                    var scored = query with { Types = scoredTypes };
                    optimised = (await contents.CountByStatusAsync(SeoAssessmentStore.Filter(scored, 1, "good"), cancellationToken)).GetValueOrDefault(ContentStatus.Published);
                    needsAttention = (await contents.CountByStatusAsync(SeoAssessmentStore.Filter(scored, 1, "needs-attention"), cancellationToken)).GetValueOrDefault(ContentStatus.Published);
                }
            }
        }
        var unscored = Math.Max(0, published - optimised - needsAttention);

        return new JsonObject
        {
            ["published"] = published,
            ["optimized"] = optimised,
            ["needsAttention"] = needsAttention,
            ["unscored"] = unscored,
            ["noindex"] = unindexed,
            ["cornerstone"] = cornerstone,
            ["missingTitle"] = missingTitle,
            ["missingDescription"] = missingDescription,
            ["terms"] = termOptions,
            ["analysis"] = new JsonArray(
                new JsonObject { ["status"] = "optimized", ["count"] = optimised },
                new JsonObject { ["status"] = "needs-attention", ["count"] = needsAttention },
                new JsonObject { ["status"] = "unscored", ["count"] = unscored }),
        };
    }

    public async Task<JsonObject> BulkListAsync(string? type, string? search, string? status, string? quality, string? readability, string? image,
        string? taxonomy, long? term, string? field, string? ids, int page, CancellationToken cancellationToken)
    {
        var definition = types.Find(type ?? "post");
        var settings = await store.GetAsync(cancellationToken);
        if (definition is null || definition.Field(SeoFields.Title) is null || !settings.ForType(definition.Name).Controls)
            throw new InvalidDataException("Select a content type with SEO controls enabled.");
        var states = Split(status).Select(static value => value == "future" ? ContentStatus.Scheduled : value).ToArray();
        var fields = Split(field);
        if (states.Any(state => !Statuses.Contains(state, StringComparer.Ordinal)) || search?.Length > 250
            || fields.Any(key => !MetadataFilters.Contains(key, StringComparer.Ordinal))
            || quality is { Length: > 0 } && quality is not ("all" or "optimized" or "needs-attention" or "noindex" or "cornerstone")
                && !SeoAssessmentStore.Levels.Contains(quality, StringComparer.Ordinal)
            || readability is { Length: > 0 } && !SeoAssessmentStore.Levels.Contains(readability, StringComparer.Ordinal)
            || image is { Length: > 0 } && !SeoAssessmentStore.ImageCodes.Contains(image, StringComparer.Ordinal))
        {
            throw new InvalidDataException("The content filter is invalid.");
        }
        var query = ContentQuery.For(definition.Name) with
        {
            Search = search?.Trim(),
            Statuses = states.Length == 0 ? Statuses : states,
            Ids = SelectedIds(ids),
        };
        query = await FilterTermAsync(query, GetTaxonomy(taxonomy, query.Types, term), term, cancellationToken);
        if (quality is { Length: > 0 } && quality is not ("all" or "noindex" or "cornerstone"))
            query = SeoAssessmentStore.Filter(query, 1, quality == "optimized" ? "good" : quality);
        if (readability is { Length: > 0 })
            query = SeoAssessmentStore.Filter(query, 2, readability);
        if (image is { Length: > 0 })
            query = SeoAssessmentStore.Filter(query, 3, image);
        var capabilityType = definition.CapabilityType ?? definition.Name;
        var editOthers = await capabilities.HasAsync(current.Principal, Capabilities.Content(capabilityType, Capabilities.EditOthers), cancellationToken);
        var editPrivate = await capabilities.HasAsync(current.Principal, Capabilities.Content(capabilityType, Capabilities.ReadPrivate), cancellationToken);
        if (!editOthers)
            query = query with { AuthorId = current.Id ?? -1 };
        if (!editPrivate)
            query = query with { PrivateAuthorId = current.Id ?? -1 };

        var items = new JsonArray();
        var total = 0;
        var offset = (page - 1) * PageSize;
        var rule = settings.ForType(definition.Name);
        if (quality is not ("noindex" or "cornerstone") && fields.Length == 0 && editOthers && editPrivate)
        {
            var result = await contents.QueryAsync(query.Paged(page, PageSize), cancellationToken);
            total = result.Total;
            foreach (var content in result.Items)
            {
                if (await authorizer.CanAsync(current.Principal, ContentOperation.Edit, content, cancellationToken))
                    items.Add(await RowAsync(content, cancellationToken));
            }
        }
        else
        {
            await foreach (var content in ReadAsync(query, cancellationToken))
            {
                if (!Matches(content, rule, quality) || !MatchesField(content, rule, fields)
                    || !await authorizer.CanAsync(current.Principal, ContentOperation.Edit, content, cancellationToken))
                {
                    continue;
                }
                if (total >= offset && items.Count < PageSize)
                    items.Add(await RowAsync(content, cancellationToken));
                total++;
            }
        }

        return new JsonObject { ["items"] = items, ["total"] = total, ["page"] = page, ["pageSize"] = PageSize };
    }

    private TaxonomyDefinition? GetTaxonomy(string? taxonomy, IReadOnlyList<string> selectedTypes, long? term)
    {
        if (string.IsNullOrEmpty(taxonomy) && term is null)
            return null;
        if (taxonomy is not null && taxonomies.Find(taxonomy) is { IsPublic: true } definition
            && selectedTypes.Any(name => types.Find(name) is { } type && definition.AppliesTo(type)))
        {
            return definition;
        }
        throw new InvalidDataException("The content filter is invalid.");
    }

    private async Task<ContentQuery> FilterTermAsync(ContentQuery query, TaxonomyDefinition? taxonomy, long? term, CancellationToken cancellationToken)
    {
        if (term is null)
            return query;
        if (taxonomy is null || term <= 0 || await terms.GetAsync(term.Value, cancellationToken) is not { } chosen
            || chosen.Taxonomy != taxonomy.Name)
        {
            throw new InvalidDataException("The content filter is invalid.");
        }
        return query with { TermFilters = [new TermFilter(taxonomy.Name, [], [term.Value])] };
    }

    private static string[] Split(string? input) => input?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static long[] SelectedIds(string? input)
    {
        var values = Split(input);
        if (values.Length > 100 || (!string.IsNullOrEmpty(input) && values.Length == 0))
            throw new InvalidDataException("The content filter is invalid.");
        var ids = new long[values.Length];
        for (var index = 0; index < values.Length; index++)
        {
            if (!long.TryParse(values[index], NumberStyles.None, CultureInfo.InvariantCulture, out ids[index]) || ids[index] <= 0)
                throw new InvalidDataException("The content filter is invalid.");
        }
        return [.. ids.Distinct()];
    }

    public async Task<JsonObject> BulkSaveAsync(SeoBulkRequest request, CancellationToken cancellationToken)
    {
        if (request.Items is null || request.Items.Length is < 1 or > 100 || request.Items.Any(static item => item is null || item.Id <= 0 || item.Version is null or < 0)
            || request.Items.Select(static item => item.Id).Distinct().Count() != request.Items.Length)
        {
            throw new InvalidDataException("Select between one and 100 distinct items.");
        }

        var settings = await store.GetAsync(cancellationToken);
        var results = new JsonArray();
        foreach (var item in request.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = new JsonObject { ["id"] = item.Id };
            results.Add(result);
            try
            {
                var content = await contents.GetAsync(item.Id, cancellationToken);
                if (content is null || content.Status == ContentStatus.Trashed)
                {
                    result["status"] = "missing";
                }
                else if (!await authorizer.CanAsync(current.Principal, ContentOperation.Edit, content, cancellationToken)
                    || types.Find(content.Type)?.Field(SeoFields.Title) is null || !settings.ForType(content.Type).Controls)
                {
                    result["status"] = "forbidden";
                }
                else if (content.Version != item.Version)
                {
                    result["status"] = "conflict";
                }
                else
                {
                    await SaveItemAsync(item, content, settings, result, cancellationToken);
                }
            }
            catch (ContentConflictException)
            {
                result["status"] = "conflict";
            }
            catch (ContentNotFoundException)
            {
                result["status"] = "missing";
            }
            catch (ContentException)
            {
                result["status"] = "invalid";
            }
        }
        return new JsonObject { ["items"] = results };
    }

    private async Task SaveItemAsync(SeoBulkItem item, Content content, SeoSettings settings, JsonObject result, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, JsonElement>(content.Fields, StringComparer.Ordinal);
        Set(SeoFields.Title, item.SeoTitle);
        Set(SeoFields.Description, item.Description);
        Set(SeoFields.Keywords, item.Keywords);
        Set(SeoFields.OpenGraphTitle, item.OgTitle);
        Set(SeoFields.OpenGraphDescription, item.OgDescription);
        if (settings.Features.SeoAnalysis)
            Set(SeoFields.Keyphrase, item.Keyphrase);

        if (ContentFields.Equal(fields, content.Fields))
        {
            result["status"] = "saved";
            result["version"] = content.Version;
            return;
        }

        var saved = await contents.SaveAsync(MetadataDraft(content, fields), cancellationToken);
        result["status"] = saved.Content is not null ? "saved" : "invalid";
        if (saved.Content is { } updated)
            result["version"] = updated.Version;
        else if (saved.Messages.Count > 0)
            result["message"] = saved.Messages[0];

        void Set(string field, string? text)
        {
            if (text is null)
                return;
            if (string.IsNullOrWhiteSpace(text))
                fields.Remove(field);
            else
                fields[field] = JsonSerializer.SerializeToElement(text, FieldJsonContext.Default.String);
        }
    }

    internal static ContentDraft MetadataDraft(Content content, IReadOnlyDictionary<string, JsonElement> fields) => content.ToDraft() with
    {
        Fields = fields,
        Locale = content.Locale,
        Template = content.Template,
        SortOrder = content.SortOrder,
        // 正文与样式来自已校验的存储，批量编辑只改变声明字段。
        AllowUnfilteredHtml = true,
        AllowCustomCss = true,
    };

    private async Task<JsonObject> RowAsync(Content content, CancellationToken cancellationToken) => new()
    {
        ["id"] = content.Id,
        ["type"] = content.Type,
        ["version"] = content.Version,
        ["title"] = content.Title,
        ["status"] = content.Status,
        ["url"] = content.IsPublished ? router.PermalinkFor(content) : null,
        ["editUrl"] = content.Type switch
        {
            "post" => string.Create(CultureInfo.InvariantCulture, $"/admin/posts/{content.Id}"),
            "page" => string.Create(CultureInfo.InvariantCulture, $"/admin/pages/{content.Id}"),
            "pattern" => string.Create(CultureInfo.InvariantCulture, $"/admin/patterns/{content.Id}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"/admin/content/{content.Type}/{content.Id}"),
        },
        ["seoTitle"] = content.Fields.GetText(SeoFields.Title) ?? "",
        ["description"] = content.Fields.GetText(SeoFields.Description) ?? "",
        ["keywords"] = content.Fields.GetText(SeoFields.Keywords) ?? "",
        ["keyphrase"] = content.Fields.GetText(SeoFields.Keyphrase) ?? "",
        ["ogTitle"] = content.Fields.GetText(SeoFields.OpenGraphTitle) ?? "",
        ["ogDescription"] = content.Fields.GetText(SeoFields.OpenGraphDescription) ?? "",
        ["cornerstone"] = content.Fields.GetBoolean(SeoFields.Cornerstone) ?? false,
        ["assessment"] = JsonSerializer.SerializeToNode(await assessments.GetAsync(content, cancellationToken), SeoJson.Default.SeoAssessment),
    };

    private static bool Matches(Content content, SeoRule rule, string? quality) => quality switch
    {
        "noindex" => content.IsProtected || !SeoFields.Indexable(content.Fields, rule),
        "cornerstone" => content.Fields.GetBoolean(SeoFields.Cornerstone) == true,
        _ => true,
    };

    private static bool MissingDescription(Content content, SeoRule rule)
        => SeoText.Plain(content.Fields.GetText(SeoFields.Description)) is null && SeoText.Plain(rule.Description) is null;

    private static bool MatchesField(Content content, SeoRule rule, string[] fields) => fields.Length == 0 || fields.Any(field => field switch
    {
        "missing-title" => SeoText.Plain(content.Fields.GetText(SeoFields.Title)) is null,
        "missing-description" => MissingDescription(content, rule),
        "missing-social-title" => SeoText.Plain(content.Fields.GetText(SeoFields.OpenGraphTitle)) is null && SeoText.Plain(rule.SocialTitle) is null,
        "missing-social-description" => SeoText.Plain(content.Fields.GetText(SeoFields.OpenGraphDescription)) is null && SeoText.Plain(rule.SocialDescription) is null,
        _ => false,
    });

    private async IAsyncEnumerable<Content> ReadAsync(ContentQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var page = 1; ; page++)
        {
            var result = await contents.QueryAsync(query.Paged(page, ContentQuery.MaxPageSize), cancellationToken);
            foreach (var content in result.Items)
                yield return content;
            if (!result.HasNext)
                yield break;
        }
    }
}

internal sealed class SeoBulkRequest
{
    public SeoBulkItem[] Items { get; set; } = [];
}

internal sealed class SeoBulkItem
{
    public long Id { get; set; }
    public int? Version { get; set; }
    public string? SeoTitle { get; set; }
    public string? Description { get; set; }
    public string? Keywords { get; set; }
    public string? Keyphrase { get; set; }
    public string? OgTitle { get; set; }
    public string? OgDescription { get; set; }
}
