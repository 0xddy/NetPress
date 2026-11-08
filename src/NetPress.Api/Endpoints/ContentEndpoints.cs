using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Primitives;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary><c>/api/v1/content/{type}</c>：任意内容类型的列表与增删改查、修订。类型注册即出现；读公开内容不用登录，其余按能力与资源授权。</summary>
public static class ContentEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/content/{type}").WithTags("内容");  // i18n: ignore
        group.MapGet("/", ListAsync).WithName("ListContent").WithSummary("列出某类型的内容：status、search、slug、author、parent、term.{分类法}、field.{字段}=op:value、order、orderBy、include、page、pageSize");  // i18n: ignore
        group.MapGet("/counts", CountsAsync).WithName("CountContentByStatus").WithSummary("按状态计数：与列表同样的筛选参数（search、author、parent、term.{分类法}、field.{字段}），忽略 status 与分页");  // i18n: ignore
        group.MapPost("/", CreateAsync).WithName("CreateContent").WithSummary("创建内容（要 content:{type}:create；发布要 publish）");  // i18n: ignore
        group.MapGet("/{id:long}", GetAsync).WithName("GetContent").WithSummary("读一条内容（带 ETag）");  // i18n: ignore
        group.MapPut("/{id:long}", UpdateAsync).WithName("UpdateContent").WithSummary("修改内容（If-Match 或 version 做并发检查）");  // i18n: ignore
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteContent").WithSummary("删除内容");  // i18n: ignore
        group.MapPost("/{id:long}/autosave", AutosaveAsync).WithName("AutosaveContent").WithSummary("自动保存（只取 title、excerpt、body / text、fields；每人每篇一条，不改内容本身也不动版本号）");  // i18n: ignore
        group.MapGet("/{id:long}/revisions", RevisionsAsync).WithName("ListRevisions").WithSummary("修订列表（能编辑这条才能看）");  // i18n: ignore
        group.MapGet("/{id:long}/revisions/{revisionId:long}", RevisionAsync).WithName("GetRevision").WithSummary("读一条修订：带正文与字段，给对比视图用");  // i18n: ignore
        group.MapPost("/{id:long}/revisions/{revisionId:long}/restore", RestoreAsync).WithName("RestoreRevision").WithSummary("恢复到某个修订");  // i18n: ignore
    }

    private static async Task<IResult> ListAsync(HttpContext http, string type, IContentTypeRegistry types, IContentStatusRegistry statuses, IContentStore contents, ICapabilityChecker checker, ContentJson writer, ApiOptions options, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var q = http.Request.Query;
        var requested = Split(q["status"]);
        var (query, error) = await ReadQueryAsync(http, definition, statuses, checker, requested.Count == 0 ? [ContentStatus.Published] : requested, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        var (page, size) = Paging.Read(http, ContentQuery.DefaultPageSize, options.MaxPageSize);
        query = query with
        {
            Slug = Value(q["slug"]),
            Page = page,
            PageSize = size,
            Order = ParseOrder(Value(q["order"])),
        };

        if (Value(q["orderBy"]) is { } orderBy)
        {
            var parts = orderBy.Split(':', 2);
            query = query.OrderByFieldValue(parts[0], parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase));
        }

        var result = await contents.QueryAsync(query, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        var items = await writer.WriteAsync(result.Items, IncludeSet.Parse(Value(q["include"])), http, cancellationToken);
        return Results.Ok(new PageResponse<System.Text.Json.Nodes.JsonObject>(items, result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> CountsAsync(HttpContext http, string type, IContentTypeRegistry types, IContentStatusRegistry statuses, IContentStore contents, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        // 计数一定含非公开状态，所以状态给空（不限）：要求登录且能编辑，只能编辑自己的就只数自己的
        var (query, error) = await ReadQueryAsync(http, definition, statuses, checker, [], cancellationToken);
        if (error is not null)
        {
            return error;
        }

        var counts = await contents.CountByStatusAsync(query, cancellationToken);
        var total = counts.Where(static c => c.Key != ContentStatus.Trashed).Sum(static c => c.Value);
        return Results.Ok(new ContentCountsResponse(counts, total));
    }

    /// <summary>
    /// 解析查询串里的筛选条件（search / q、author、parent、term.{分类法}、field.{字段}）并按能力限定范围：
    /// 要看非公开状态就得登录且能编辑，只能编辑自己的就把作者钉成自己。列表与计数共用。
    /// </summary>
    /// <param name="http">请求。</param>
    /// <param name="definition">内容类型。</param>
    /// <param name="statuses">状态注册表。</param>
    /// <param name="checker">能力检查。</param>
    /// <param name="requested">要查的状态；空为不限（计数用，一定含非公开状态）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>查询；没权限时 <c>Error</c> 不为 <see langword="null"/>。</returns>
    private static async Task<(ContentQuery Query, IResult? Error)> ReadQueryAsync(
        HttpContext http,
        ContentTypeDefinition definition,
        IContentStatusRegistry statuses,
        ICapabilityChecker checker,
        IReadOnlyList<string> requested,
        CancellationToken cancellationToken)
    {
        var user = http.User;
        var q = http.Request.Query;
        var query = new ContentQuery
        {
            Types = [definition.Name],
            Statuses = requested,
            Search = Value(q["search"]) ?? Value(q["q"]),
            ParentId = Long(q["parent"]),
            AuthorId = Long(q["author"]),
            Sticky = Value(q["sticky"]) is { } sticky && bool.TryParse(sticky, out var stickyValue) ? stickyValue : null,
            // 日期归档（按站点时区）：year 单给是一年，配 month / day 是一月 / 一天
            Year = Long(q["year"]) is { } year ? (int)year : null,
            Month = Long(q["month"]) is { } month ? (int)month : null,
            Day = Long(q["day"]) is { } day ? (int)day : null,
        };

        // 模板管理集合可列出所有主题，访问权限与管理模板的端点保持一致。
        if (definition.Name is NavigationOverlayTemplate.Type or TemplatePartContent.Type && !await checker.HasAsync(user, Capabilities.SiteThemes, cancellationToken))
            return (query, RequestIdentity.IsAuthenticated(user) ? CapabilityEndpointExtensions.Forbidden([Capabilities.SiteThemes]) : CapabilityEndpointExtensions.Unauthenticated());

        var restricted = requested.Count == 0 || requested.Any(s => statuses.Find(s)?.IsPublic != true);
        if (definition.Name == NavigationContent.Type && (restricted || q["context"] == "edit"))
        {
            if (!await checker.HasAsync(user, Capabilities.SiteThemes, cancellationToken))
            {
                if (restricted && requested.Count > 0)
                    return (query, Results.BadRequest());
                return (query, RequestIdentity.IsAuthenticated(user) ? CapabilityEndpointExtensions.Forbidden([Capabilities.SiteThemes]) : CapabilityEndpointExtensions.Unauthenticated());
            }
            query = query with { NoCache = true };
        }
        // 非公开状态（状态不限时也算）：要能编辑；只能编辑自己的就只看自己的
        else if (restricted)
        {
            if (!RequestIdentity.IsAuthenticated(user))
            {
                return (query, CapabilityEndpointExtensions.Unauthenticated());
            }

            var capabilityType = definition.CapabilityType ?? definition.Name;
            if (!await checker.HasAsync(user, Capabilities.Content(capabilityType, Capabilities.EditOthers), cancellationToken))
            {
                if (!await checker.HasAsync(user, Capabilities.Content(capabilityType, Capabilities.Edit), cancellationToken) || user.GetUserId() is not { } self)
                {
                    return (query, CapabilityEndpointExtensions.Forbidden([Capabilities.Content(capabilityType, Capabilities.EditOthers)]));
                }

                query = query with { AuthorId = self };
            }

            query = query with { NoCache = true };
        }

        foreach (var key in q.Keys)
        {
            if (key.StartsWith("term.", StringComparison.Ordinal))
            {
                query = query.InTerms(key["term.".Length..], Split(q[key]));
            }
            else if (key.StartsWith("field.", StringComparison.Ordinal))
            {
                var (op, value) = ParseFieldFilter(q[key].ToString());
                query = query.WhereField(key["field.".Length..], op, value);
            }
        }

        return (query, null);
    }

    private static async Task<IResult> GetAsync(HttpContext http, string type, long id, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ContentJson writer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != definition.Name)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        if (type == NavigationContent.Type && http.Request.Query["context"] == "edit" &&
            !await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, content, translator);
        }
        if (!await authorizer.CanAsync(http.User, ContentOperation.Read, content, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Read, content, translator);
        }

        // 修订数量随编辑权限和历史保留策略变化，文章版本不能单独验证这种表示。
        if (http.Request.Query["revisionCount"] == "1")
        {
            http.Response.Headers.CacheControl = "private, no-store";
        }
        else if (Etags.NotModified(http, content.Version))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        Etags.Write(http, content.Version);
        return Results.Ok(await writer.WriteAsync(content, IncludeSet.Parse(Value(http.Request.Query["include"])), http, cancellationToken));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, string type, ContentWriteRequest body, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ICapabilityChecker checker, ContentJson writer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var user = http.User;
        if (!RequestIdentity.IsAuthenticated(user))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (!await authorizer.CanCreateAsync(user, definition.Name, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(user, ContentOperation.Create, definition.Name, null));
        }

        var draft = Apply(new ContentDraft(definition.Name), body);
        if (NeedsPublish(draft.Status))
        {
            var required = authorizer.RequiredCapabilities(user, ContentOperation.Publish, definition.Name, null);
            if (!await checker.HasAllAsync(user, required, cancellationToken))
            {
                return CapabilityEndpointExtensions.Forbidden(required);
            }
        }

        var self = user.GetUserId();
        draft = draft with { AuthorId = draft.AuthorId ?? self, AllowUnfilteredHtml = await checker.HasAsync(user, Capabilities.HtmlUnfiltered, cancellationToken) };
        if (draft.AuthorId != self && !user.IsSystem())
        {
            var required = Capabilities.Content(definition.CapabilityType ?? definition.Name, Capabilities.EditOthers);
            if (!await checker.HasAsync(user, required, cancellationToken))
            {
                return CapabilityEndpointExtensions.Forbidden([required]);
            }
        }

        var result = await contents.SaveAsync(draft, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var content = result.Content!;
        Etags.Write(http, content.Version);
        return Results.Created($"/api/v1/content/{content.Type}/{content.Id.ToString(CultureInfo.InvariantCulture)}", await writer.WriteAsync(content, IncludeSet.None, http, cancellationToken));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, string type, long id, ContentWriteRequest body, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ICapabilityChecker checker, ContentJson writer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        var user = http.User;
        if (!await authorizer.CanAsync(user, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing, translator);
        }

        if (Etags.PreconditionFails(http, existing.Version))
        {
            return Problems.PreconditionFailed();
        }

        var draft = Apply(existing.ToDraft(), body);
        if (existing.Status != ContentStatus.Trashed && draft.Status == ContentStatus.Trashed &&
            !await authorizer.CanAsync(user, ContentOperation.Delete, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Delete, existing, translator);
        }
        if (draft.Status != existing.Status && NeedsPublish(draft.Status) && !await authorizer.CanAsync(user, ContentOperation.Publish, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Publish, existing, translator);
        }

        if (draft.AuthorId != existing.AuthorId && !user.IsSystem())
        {
            var required = Capabilities.Content(definition.CapabilityType ?? definition.Name, Capabilities.EditOthers);
            if (!await checker.HasAsync(user, required, cancellationToken))
            {
                return CapabilityEndpointExtensions.Forbidden([required]);
            }
        }

        draft = draft with { AllowUnfilteredHtml = await checker.HasAsync(user, Capabilities.HtmlUnfiltered, cancellationToken), Version = body.Version ?? existing.Version };
        var result = await contents.SaveAsync(draft, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        Etags.Write(http, result.Content!.Version);
        return Results.Ok(await writer.WriteAsync(result.Content!, IncludeSet.None, http, cancellationToken));
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, string type, long id, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Delete, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Delete, existing, translator);
        }

        if (Etags.PreconditionFails(http, existing.Version))
            return Problems.PreconditionFailed();
        if (http.Request.Headers.IfMatch.Count > 0 && http.Request.Headers.IfMatch != "*" && contents is IVersionedContentDeletion versioned)
        {
            if (!await versioned.DeleteVersionAsync(id, existing.Version, cancellationToken))
                return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }
        else
        {
            await contents.DeleteAsync(id, cancellationToken);
        }
        return Results.NoContent();
    }

    private static async Task<IResult> RevisionsAsync(HttpContext http, string type, long id, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing, translator);
        }

        var includeAutosaves = string.Equals(Value(http.Request.Query["autosaves"]), "true", StringComparison.OrdinalIgnoreCase);
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.Request.Query["summary"] == "1")
        {
            var headers = await contents.RevisionHeadersAsync(id, includeAutosaves, cancellationToken);
            var authorIds = headers.Where(static r => r.AuthorId.HasValue).Select(static r => r.AuthorId.GetValueOrDefault()).Distinct().ToArray();
            var authors = await users.ForIdsAsync(authorIds, cancellationToken);
            var items = headers.Select(r => new RevisionHeaderResponse(r.Id, r.Kind.ToString().ToLowerInvariant(), r.AuthorId,
                r.AuthorId is long authorId ? authors.GetValueOrDefault(authorId)?.DisplayName : null, r.Title, r.CreatedAt)).ToArray();
            return Results.Ok(new PageResponse<RevisionHeaderResponse>(items, 1, Math.Max(items.Length, 1), items.Length));
        }
        var revisions = await contents.RevisionsAsync(id, includeAutosaves, cancellationToken);
        return Results.Ok(new PageResponse<RevisionResponse>([.. revisions.Select(Mappers.ToResponse)], 1, Math.Max(revisions.Count, 1), revisions.Count));
    }

    private static async Task<IResult> AutosaveAsync(HttpContext http, string type, long id, ContentWriteRequest body, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing, translator);
        }

        // 自动保存只覆盖编辑器里正在改的几项，其余沿用当前内容；不走保存路径，所以内容本身与版本号都不变
        var draft = ApplyAutosave(existing.ToDraft(), body);
        return Results.Ok(Mappers.ToResponse(await contents.AutosaveAsync(draft, cancellationToken)));
    }

    private static async Task<IResult> RevisionAsync(HttpContext http, string type, long id, long revisionId, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing, translator);
        }

        var revision = await contents.GetRevisionAsync(revisionId, cancellationToken);
        if (revision is null || revision.ContentId != id)
        {
            return Problems.NotFound("Content.ContentHasNoRevisionNumbered", id, revisionId);
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(Mappers.ToResponse(revision));
    }

    private static async Task<IResult> RestoreAsync(HttpContext http, string type, long id, long revisionId, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ContentJson writer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound("BlockPreviewContext.ContentTypeIsNotRegistered", type);
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing, translator);
        }

        if (Etags.PreconditionFails(http, existing.Version))
        {
            return Problems.PreconditionFailed();
        }

        var result = await contents.RestoreAsync(id, revisionId, existing.Version, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        Etags.Write(http, result.Content!.Version);
        return Results.Ok(await writer.WriteAsync(result.Content!, IncludeSet.None, http, cancellationToken));
    }

    /// <summary>请求体 → 草稿：没给的属性保持底稿的值。</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<long>> ApplyTerms(ContentDraft draft, ContentWriteRequest body)
    {
        if (body.Terms is not { } terms)
            return draft.Terms;
        var updated = JsonFields.ToTerms(terms);
        // 旧客户端只提交可见分类法，文章形式由专门的 format 字段或显式的术语关系更新。
        if (draft.Terms.TryGetValue(PostFormats.Taxonomy, out var format))
            updated.TryAdd(PostFormats.Taxonomy, format);
        return updated;
    }

    internal static ContentDraft Apply(ContentDraft draft, ContentWriteRequest body) => draft with
    {
        Title = body.Title ?? draft.Title,
        Slug = body.Slug ?? draft.Slug,
        Status = body.Status ?? draft.Status,
        Excerpt = body.Excerpt ?? draft.Excerpt,
        Body = body.Body ?? (body.Text is { } text ? BlockTree.FromText(text) : draft.Body),
        Fields = body.Fields is { } fields ? JsonFields.ToDictionary(fields) : draft.Fields,
        CustomFields = body.CustomFields is { } customFields ? customFields.ToDictionary(static pair => pair.Key, static pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal) : draft.CustomFields,
        Terms = ApplyTerms(draft, body),
        Format = body.Format,
        FeaturedMediaId = body.FeaturedMediaId == 0 ? null : body.FeaturedMediaId ?? draft.FeaturedMediaId,
        AuthorId = body.AuthorId ?? draft.AuthorId,
        ParentId = body.ParentId == 0 ? null : body.ParentId ?? draft.ParentId,
        SortOrder = body.SortOrder ?? draft.SortOrder,
        Template = body.Template ?? draft.Template,
        Locale = body.Locale ?? draft.Locale,
        PublishedAt = body.PublishedAt ?? draft.PublishedAt,
        Password = body.Password is null ? draft.Password : (body.Password.Length == 0 ? null : body.Password),
        Sticky = body.Sticky ?? draft.Sticky,
        CommentsOpen = body.CommentsOpen ?? draft.CommentsOpen,
        Version = body.Version ?? draft.Version,
    };

    /// <summary>请求体 → 自动保存的草稿：只取编辑器会改的标题、摘要、正文与字段，其余（状态、slug、作者……）沿用当前内容。</summary>
    private static ContentDraft ApplyAutosave(ContentDraft draft, ContentWriteRequest body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return draft with
        {
            Title = body.Title ?? draft.Title,
            Excerpt = body.Excerpt ?? draft.Excerpt,
            Body = body.Body ?? (body.Text is { } text ? BlockTree.FromText(text) : draft.Body),
            Fields = body.Fields is { } fields ? JsonFields.ToDictionary(fields) : draft.Fields,
            CustomFields = body.CustomFields is { } customFields ? customFields.ToDictionary(static pair => pair.Key, static pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal) : draft.CustomFields,
        };
    }

    private static bool NeedsPublish(string status) => status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private;

    private static IResult Denied(HttpContext http, IContentAuthorizer authorizer, ContentOperation operation, Content content, IStringLocalizer translator) =>
        RequestIdentity.IsAuthenticated(http.User)
            ? CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, operation, content.Type, content))
            : CapabilityEndpointExtensions.Unauthenticated();

    private static ContentOrder ParseOrder(string? value) => value?.ToLowerInvariant() switch
    {
        "published_asc" or "oldest" => ContentOrder.PublishedAscending,
        "updated_desc" or "updated" => ContentOrder.UpdatedDescending,
        "title" or "title_asc" => ContentOrder.TitleAscending,
        "title_desc" => ContentOrder.TitleDescending,
        "sort" or "sort_order" => ContentOrder.SortOrder,
        _ => ContentOrder.PublishedDescending,
    };

    private static (FieldOp Op, string Value) ParseFieldFilter(string raw)
    {
        var colon = raw.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0)
        {
            var op = raw[..colon].ToLowerInvariant() switch
            {
                "eq" => FieldOp.Equal,
                "ne" => FieldOp.NotEqual,
                "gt" => FieldOp.Greater,
                "gte" => FieldOp.GreaterOrEqual,
                "lt" => FieldOp.Less,
                "lte" => FieldOp.LessOrEqual,
                "contains" => FieldOp.Contains,
                "starts" or "startswith" => FieldOp.StartsWith,
                _ => (FieldOp?)null,
            };
            if (op is { } parsed)
            {
                return (parsed, raw[(colon + 1)..]);
            }
        }

        return (FieldOp.Equal, raw);
    }

    internal static string? Value(StringValues values) => values.Count == 0 || string.IsNullOrWhiteSpace(values.ToString()) ? null : values.ToString();

    internal static long? Long(StringValues values) => long.TryParse(values.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    internal static IReadOnlyList<string> Split(StringValues values) =>
        [.. values.SelectMany(static v => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
}
