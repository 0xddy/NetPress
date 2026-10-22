using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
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
        var group = api.MapGroup("/content/{type}").WithTags("内容");
        group.MapGet("/", ListAsync).WithName("ListContent").WithSummary("列出某类型的内容：status、search、slug、author、parent、term.{分类法}、field.{字段}=op:value、order、orderBy、include、page、pageSize");
        group.MapPost("/", CreateAsync).WithName("CreateContent").WithSummary("创建内容（要 content:{type}:create；发布要 publish）");
        group.MapGet("/{id:long}", GetAsync).WithName("GetContent").WithSummary("读一条内容（带 ETag）");
        group.MapPut("/{id:long}", UpdateAsync).WithName("UpdateContent").WithSummary("修改内容（If-Match 或 version 做并发检查）");
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteContent").WithSummary("删除内容");
        group.MapGet("/{id:long}/revisions", RevisionsAsync).WithName("ListRevisions").WithSummary("修订列表（能编辑这条才能看）");
        group.MapPost("/{id:long}/revisions/{revisionId:long}/restore", RestoreAsync).WithName("RestoreRevision").WithSummary("恢复到某个修订");
    }

    private static async Task<IResult> ListAsync(HttpContext http, string type, IContentTypeRegistry types, IContentStatusRegistry statuses, IContentStore contents, ICapabilityChecker checker, ContentJson writer, ApiOptions options, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound($"内容类型 {type} 没有注册");
        }

        var user = http.User;
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, ContentQuery.DefaultPageSize, options.MaxPageSize);
        var requested = Split(q["status"]);
        var query = new ContentQuery
        {
            Types = [definition.Name],
            Statuses = requested.Count == 0 ? [ContentStatus.Published] : requested,
            Slug = Value(q["slug"]),
            Search = Value(q["search"]) ?? Value(q["q"]),
            ParentId = Long(q["parent"]),
            AuthorId = Long(q["author"]),
            Page = page,
            PageSize = size,
            Order = ParseOrder(Value(q["order"])),
        };

        // 非公开状态：要能编辑；只能编辑自己的就只看自己的
        var nonPublic = query.Statuses.Where(s => statuses.Find(s)?.IsPublic != true).ToList();
        if (nonPublic.Count > 0)
        {
            if (!RequestIdentity.IsAuthenticated(user))
            {
                return CapabilityEndpointExtensions.Unauthenticated();
            }

            var capabilityType = definition.CapabilityType ?? definition.Name;
            if (!await checker.HasAsync(user, Capabilities.Content(capabilityType, Capabilities.EditOthers), cancellationToken))
            {
                if (!await checker.HasAsync(user, Capabilities.Content(capabilityType, Capabilities.Edit), cancellationToken) || user.GetUserId() is not { } self)
                {
                    return CapabilityEndpointExtensions.Forbidden([Capabilities.Content(capabilityType, Capabilities.EditOthers)]);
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

    private static async Task<IResult> GetAsync(HttpContext http, string type, long id, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ContentJson writer, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound($"内容类型 {type} 没有注册");
        }

        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != definition.Name)
        {
            return Problems.NotFound($"内容 {id} 不存在");
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Read, content, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Read, content);
        }

        if (Etags.NotModified(http, content.Version))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        Etags.Write(http, content.Version);
        return Results.Ok(await writer.WriteAsync(content, IncludeSet.Parse(Value(http.Request.Query["include"])), http, cancellationToken));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, string type, ContentWriteRequest body, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ICapabilityChecker checker, ContentJson writer, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound($"内容类型 {type} 没有注册");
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

    private static async Task<IResult> UpdateAsync(HttpContext http, string type, long id, ContentWriteRequest body, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ICapabilityChecker checker, ContentJson writer, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound($"内容类型 {type} 没有注册");
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound($"内容 {id} 不存在");
        }

        var user = http.User;
        if (!await authorizer.CanAsync(user, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing);
        }

        if (Etags.PreconditionFails(http, existing.Version))
        {
            return Problems.PreconditionFailed();
        }

        var draft = Apply(existing.ToDraft(), body);
        if (draft.Status != existing.Status && NeedsPublish(draft.Status) && !await authorizer.CanAsync(user, ContentOperation.Publish, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Publish, existing);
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

    private static async Task<IResult> DeleteAsync(HttpContext http, string type, long id, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound($"内容类型 {type} 没有注册");
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound($"内容 {id} 不存在");
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Delete, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Delete, existing);
        }

        await contents.DeleteAsync(id, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> RevisionsAsync(HttpContext http, string type, long id, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound($"内容类型 {type} 没有注册");
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound($"内容 {id} 不存在");
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing);
        }

        var includeAutosaves = string.Equals(Value(http.Request.Query["autosaves"]), "true", StringComparison.OrdinalIgnoreCase);
        var revisions = await contents.RevisionsAsync(id, includeAutosaves, cancellationToken);
        return Results.Ok(new PageResponse<RevisionResponse>([.. revisions.Select(Mappers.ToResponse)], 1, Math.Max(revisions.Count, 1), revisions.Count));
    }

    private static async Task<IResult> RestoreAsync(HttpContext http, string type, long id, long revisionId, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ContentJson writer, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition)
        {
            return Problems.NotFound($"内容类型 {type} 没有注册");
        }

        var existing = await contents.GetAsync(id, cancellationToken);
        if (existing is null || existing.Type != definition.Name)
        {
            return Problems.NotFound($"内容 {id} 不存在");
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, existing, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, existing);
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
    internal static ContentDraft Apply(ContentDraft draft, ContentWriteRequest body) => draft with
    {
        Title = body.Title ?? draft.Title,
        Slug = body.Slug ?? draft.Slug,
        Status = body.Status ?? draft.Status,
        Excerpt = body.Excerpt ?? draft.Excerpt,
        Body = body.Body ?? (body.Text is { } text ? BlockTree.FromText(text) : draft.Body),
        Fields = body.Fields is { } fields ? JsonFields.ToDictionary(fields) : draft.Fields,
        Terms = body.Terms is { } terms ? JsonFields.ToTerms(terms) : draft.Terms,
        FeaturedMediaId = body.FeaturedMediaId ?? draft.FeaturedMediaId,
        AuthorId = body.AuthorId ?? draft.AuthorId,
        ParentId = body.ParentId ?? draft.ParentId,
        SortOrder = body.SortOrder ?? draft.SortOrder,
        Template = body.Template ?? draft.Template,
        Locale = body.Locale ?? draft.Locale,
        PublishedAt = body.PublishedAt ?? draft.PublishedAt,
        Version = body.Version ?? draft.Version,
    };

    private static bool NeedsPublish(string status) => status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private;

    private static IResult Denied(HttpContext http, IContentAuthorizer authorizer, ContentOperation operation, Content content) =>
        RequestIdentity.IsAuthenticated(http.User)
            ? CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, operation, content.Type, content))
            : CapabilityEndpointExtensions.Unauthenticated();

    private static ContentOrder ParseOrder(string? value) => value?.ToLowerInvariant() switch
    {
        "published_asc" or "oldest" => ContentOrder.PublishedAscending,
        "updated_desc" or "updated" => ContentOrder.UpdatedDescending,
        "title" or "title_asc" => ContentOrder.TitleAscending,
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
