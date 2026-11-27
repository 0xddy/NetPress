using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Primitives;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Settings;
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
        PublicRestResponseCache.MarkCoreEndpoint(group.MapGet("/", ListAsync)).WithName("ListContent").WithSummary("列出某类型的内容：status、search、slug、author、parent、term.{分类法}、field.{字段}=op:value、order、orderBy、include、page、pageSize");  // i18n: ignore
        PublicRestResponseCache.MarkCoreEndpoint(group.MapMethods("/", [HttpMethods.Head], ListAsync)).WithName("HeadContentList");
        group.MapGet("/counts", CountsAsync).WithName("CountContentByStatus").WithSummary("按状态计数：与列表同样的筛选参数（search、author、parent、term.{分类法}、field.{字段}），忽略 status 与分页");  // i18n: ignore
        group.MapGet("/custom-field-keys", CustomFieldKeysAsync).WithName("ListCustomFieldKeys").Produces<string[]>().WithSummary("列出编辑器可以复用的公开自定义字段名"); // i18n: ignore
        group.MapPost("/", CreateAsync).WithName("CreateContent").WithSummary("创建内容（要 content:{type}:create；发布要 publish）");  // i18n: ignore
        PublicRestResponseCache.MarkCoreEndpoint(group.MapGet("/{id:long}", GetAsync)).WithName("GetContent").WithSummary("读一条内容（带 ETag）");  // i18n: ignore
        PublicRestResponseCache.MarkCoreEndpoint(group.MapMethods("/{id:long}", [HttpMethods.Head], GetAsync)).WithName("HeadContent");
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

        var anonFieldFilter = !RequestIdentity.IsAuthenticated(http.User) && query.FieldFilters.Count > 0;
        if (anonFieldFilter)
        {
            query = query with { ExcludeProtected = true };
        }

        if (definition.IsPublic && !query.NoCache && !anonFieldFilter && await PublicRestResponseCache.ReadAsync(http) is { } cached)
        {
            return cached;
        }

        // 本次 REST 条目基于数据库版本。回源结果也必须来自数据库，避免其它节点的查询快照写入新版本。
        if (PublicRestResponseCache.IsMiss(http))
        {
            query = query with { NoCache = true };
        }
        var result = await contents.QueryAsync(query, cancellationToken);
        if (anonFieldFilter || result.Items.Any(static item => item.IsProtected))
        {
            http.Response.Headers.CacheControl = "private, no-store";
            PublicRestResponseCache.Exclude(http);
        }
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        var items = await writer.WriteAsync(result.Items, IncludeSet.Parse(Value(q["include"])), http, cancellationToken);
        if (items.Any(HasEditorFields))
        {
            PublicRestResponseCache.Exclude(http);
        }
        return Results.Ok(new PageResponse<System.Text.Json.Nodes.JsonObject>(items, result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> CustomFieldKeysAsync(HttpContext http, string type, long? id, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(type) is not { } definition || !definition.Has(ContentFeature.CustomFields))
            return Results.NotFound();

        var user = http.User;
        if (!RequestIdentity.IsAuthenticated(user))
            return CapabilityEndpointExtensions.Unauthenticated();

        if (id is { } contentId)
        {
            if (await contents.GetAsync(contentId, cancellationToken) is not { } content || content.Type != definition.Name)
                return Results.NotFound();
            if (!await authorizer.CanAsync(user, ContentOperation.Edit, content, cancellationToken))
                return Denied(http, authorizer, ContentOperation.Edit, content, translator);
        }
        else if (!await authorizer.CanCreateAsync(user, definition.Name, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(user, ContentOperation.Create, definition.Name, null));
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(await contents.ListPublicCustomFieldKeysAsync(definition.Name, cancellationToken));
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

        var restricted = (!definition.IsPublic && definition.Name != NavigationContent.Type)
            || requested.Count == 0
            || requested.Any(s => statuses.Find(s)?.IsPublic != true);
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
            else if (!await checker.HasAsync(user, Capabilities.Content(capabilityType, Capabilities.ReadPrivate), cancellationToken))
            {
                query = query with { PrivateAuthorId = user.GetUserId() ?? -1 };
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

    private static async Task<IResult> GetAsync(HttpContext http, string type, long id, IContentTypeRegistry types, IContentStatusRegistry statuses, IContentStore contents, IContentAuthorizer authorizer, IContentPasswordGate passwords, ContentJson writer, ISiteOptions site, IStringLocalizer translator, CancellationToken cancellationToken)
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

        var quickEdit = SitePageQuickEdit(http, type);
        var editContext = http.Request.Query["context"] == "edit";
        if ((quickEdit || editContext && type is NavigationContent.Type or PatternContent.Type) &&
            !await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Edit, content, translator);
        }
        if (!await authorizer.CanAsync(http.User, ContentOperation.Read, content, cancellationToken))
        {
            return Denied(http, authorizer, ContentOperation.Read, content, translator);
        }

        var attachedParent = false;
        if (content.Type == MediaContentType.Name && http.RequestServices.GetService<IMediaLibrary>() is { } media
            && await media.GetAsync(id, cancellationToken) is { } attachment)
        {
            if (!await MediaEndpoints.CanViewAttachmentAsync(http.User, attachment.AttachedTo, new Dictionary<long, Content?>(), contents, authorizer, cancellationToken))
            {
                return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
            }

            attachedParent = attachment.AttachedTo is not null;
        }

        if (quickEdit && http.Request.Query.TryGetValue("parentSearch", out var parentSearch))
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var search = parentSearch.ToString().Trim();
            if (search.Length > 200)
            {
                return Problems.BadRequest("EditorNotes.InvalidSearch");
            }
            var matches = await contents.QueryAsync(ContentQuery.For("page") with
            {
                Search = search,
                ExcludeIds = [id],
                Statuses = [.. ContentStatus.All.Where(static status => status != ContentStatus.Trashed)],
                PageSize = 25,
                Order = ContentOrder.TitleAscending,
                NoCache = true,
            }, cancellationToken);
            var options = new JsonArray();
            foreach (var match in matches.Items)
            {
                if (await ValidQuickParentAsync(contents, authorizer, http, id, match.Id, cancellationToken))
                {
                    options.Add(new JsonObject { ["id"] = match.Id, ["title"] = match.Title });
                }
            }
            return Results.Ok(options);
        }

        var include = IncludeSet.Parse(Value(http.Request.Query["include"]));
        // 关联数据、密码和修订权限可以在文章版本不变时改变响应。
        if (include != IncludeSet.None || content.IsProtected || attachedParent || quickEdit || type == PatternContent.Type && editContext || http.Request.Query["revisionCount"] == "1")
        {
            http.Response.Headers.CacheControl = "private, no-store";
            PublicRestResponseCache.Exclude(http);
        }
        else if (Etags.NotModified(http, content.Version))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        var password = http.Request.Query["password"];
        if (content.IsProtected && !StringValues.IsNullOrEmpty(password) && !passwords.Matches(content, password.ToString()))
            return Problems.Problem(StatusCodes.Status403Forbidden, "Ability.NoPermission", "PostPassword.Invalid");

        // 保留写入时 If-Match 所需的版本标签。
        Etags.Write(http, content.Version);
        if (include == IncludeSet.None && definition.IsPublic && !content.IsProtected && !attachedParent && !quickEdit && !editContext && statuses.Find(content.Status)?.IsPublic == true
            && await PublicRestResponseCache.ReadAsync(http, content.Version.ToString(CultureInfo.InvariantCulture)) is { } cached)
        {
            return cached;
        }

        var response = await writer.WriteAsync(content, include, http, cancellationToken);
        if (HasEditorFields(response))
        {
            PublicRestResponseCache.Exclude(http);
        }
        if (type == PatternContent.Type && editContext)
            response["canEdit"] = true;
        if (quickEdit)
        {
            response.Remove("password");
            response["hasPassword"] = content.IsProtected;
            response["canEditTemplate"] = await CanQuickEditTemplateAsync(site, content.Id, cancellationToken);
        }
        return Results.Ok(response);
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

        if (!JsonFields.TryToTerms(body.Terms, out _))
        {
            return Results.BadRequest();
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

        if (http.Request.Query["editor"] == "block" && !definition.BlockEditorOnly && definition.Has(ContentFeature.Body) &&
            http.RequestServices.GetService<NetPress.Admin.IClassicEditor>() is { } editors && (await editors.ReadSettingsAsync(cancellationToken)).AllowSwitching)
        {
            editors.SetCreationEditor(definition.Name, classic: false);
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

    private static async Task<IResult> UpdateAsync(HttpContext http, string type, long id, ContentWriteRequest body, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ICapabilityChecker checker, ContentJson writer, ISiteOptions site, TimeProvider time, IStringLocalizer translator, CancellationToken cancellationToken)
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

        var quickEdit = SitePageQuickEdit(http, type);
        if (quickEdit && body.Version is null && (http.Request.Headers.IfMatch.Count == 0 || http.Request.Headers.IfMatch == "*"))
        {
            return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
        }

        if (!JsonFields.TryToTerms(body.Terms, out _))
        {
            return Results.BadRequest();
        }

        var original = existing.ToDraft();
        var draft = Apply(original, body);
        if (quickEdit)
        {
            draft = draft with { Format = original.Format };
            if (draft.Template != existing.Template && !await CanQuickEditTemplateAsync(site, id, cancellationToken))
            {
                return Problems.Rejected([translator["SiteEditor.ReadingTemplateLocked"].Value]);
            }
            if (draft.ParentId is { } parentId && draft.ParentId != existing.ParentId &&
                !await ValidQuickParentAsync(contents, authorizer, http, id, parentId, cancellationToken))
            {
                return Problems.Rejected([translator["SiteEditor.InvalidParent"].Value]);
            }

            var now = time.GetUtcNow();
            if (existing.Status == ContentStatus.Scheduled && draft.Status != ContentStatus.Scheduled &&
                existing.PublishedAt > now && body.PublishedAt is null)
            {
                draft = draft with { PublishedAt = now };
            }
            if (draft.Status == ContentStatus.Private && draft.Status != existing.Status)
            {
                draft = draft with { Password = null };
            }
            if (draft.Status == ContentStatus.Scheduled && (draft.Status != existing.Status || draft.PublishedAt != existing.PublishedAt) &&
                (draft.PublishedAt is not { } scheduled || scheduled <= now))
            {
                return Problems.Rejected([translator["SiteEditor.FutureDateRequired"].Value]);
            }
        }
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
        var response = await writer.WriteAsync(result.Content!, IncludeSet.None, http, cancellationToken);
        if (quickEdit)
        {
            response.Remove("password");
        }
        return Results.Ok(response);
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
        if (contents is not IVersionedContentDeletion versioned)
            return Results.StatusCode(StatusCodes.Status501NotImplemented);
        if (!await versioned.DeleteVersionAsync(id, existing.Version, cancellationToken))
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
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

    private static async Task<IResult> AutosaveAsync(HttpContext http, string type, long id, ContentWriteRequest body, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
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
        var draft = ApplyAutosave(existing.ToDraft(), body) with
        {
            AllowUnfilteredHtml = await checker.HasAsync(http.User, Capabilities.HtmlUnfiltered, cancellationToken),
        };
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

    private static async Task<IResult> RestoreAsync(HttpContext http, string type, long id, long revisionId, DateTimeOffset? revisionAt, IContentTypeRegistry types, IContentStore contents, IContentAuthorizer authorizer, ContentJson writer, IStringLocalizer translator, CancellationToken cancellationToken)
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

        var result = revisionAt is { } snapshot
            ? await contents.RestoreSnapshotAsync(id, revisionId, existing.Version, snapshot, cancellationToken)
            : await contents.RestoreAsync(id, revisionId, existing.Version, cancellationToken);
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

    internal static ContentDraft Apply(ContentDraft draft, ContentWriteRequest body)
    {
        var hasMediaId = body.FeaturedMediaId is > 0;
        var clearMediaId = body.FeaturedMediaId == 0;
        var hasImageUrl = body.FeaturedImageUrl is { Length: > 0 } && !string.IsNullOrWhiteSpace(body.FeaturedImageUrl);
        var clearImageUrl = body.FeaturedImageUrl is not null && string.IsNullOrWhiteSpace(body.FeaturedImageUrl);
        long? featuredMediaId;
        string? featuredImageUrl;
        string? featuredImageAlt;
        if (hasMediaId && hasImageUrl)
        {
            // 同时显式提交媒体 ID 与外部图片地址：交由 ContentStore 统一返回互斥校验错误。
            featuredMediaId = body.FeaturedMediaId;
            featuredImageUrl = body.FeaturedImageUrl!.Trim();
            featuredImageAlt = body.FeaturedImageAlt is null ? null : (string.IsNullOrWhiteSpace(body.FeaturedImageAlt) ? null : body.FeaturedImageAlt.Trim());
        }
        else if (hasMediaId)
        {
            featuredMediaId = body.FeaturedMediaId;
            featuredImageUrl = null;
            featuredImageAlt = null;
        }
        else if (hasImageUrl)
        {
            var nextUrl = body.FeaturedImageUrl!.Trim();
            featuredMediaId = null;
            featuredImageUrl = nextUrl;
            featuredImageAlt = body.FeaturedImageAlt is null
                ? (string.Equals(draft.FeaturedImageUrl, nextUrl, StringComparison.Ordinal) ? draft.FeaturedImageAlt : null)
                : (string.IsNullOrWhiteSpace(body.FeaturedImageAlt) ? null : body.FeaturedImageAlt.Trim());
        }
        else
        {
            featuredMediaId = clearMediaId ? null : body.FeaturedMediaId ?? draft.FeaturedMediaId;
            featuredImageUrl = clearImageUrl ? null : draft.FeaturedImageUrl;
            featuredImageAlt = clearImageUrl
                ? null
                : body.FeaturedImageAlt is null
                    ? draft.FeaturedImageAlt
                    : (string.IsNullOrWhiteSpace(body.FeaturedImageAlt) ? null : body.FeaturedImageAlt.Trim());
        }

        return draft with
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
            FeaturedMediaId = featuredMediaId,
            FeaturedImageUrl = featuredImageUrl,
            FeaturedImageAlt = featuredImageAlt,
            AuthorId = body.AuthorId ?? draft.AuthorId,
            ParentId = body.ParentId == 0 ? null : body.ParentId ?? draft.ParentId,
            SortOrder = body.SortOrder ?? draft.SortOrder,
            Template = body.Template is null ? draft.Template : (body.Template.Length == 0 ? null : body.Template),
            Locale = body.Locale ?? draft.Locale,
            PublishedAt = body.PublishedAt ?? draft.PublishedAt,
            Password = body.Password is null ? draft.Password : (body.Password.Length == 0 ? null : body.Password),
            Sticky = body.Sticky ?? draft.Sticky,
            CommentsOpen = body.CommentsOpen ?? draft.CommentsOpen,
            Version = body.Version ?? draft.Version,
        };
    }

    /// <summary>请求体 → 自动保存的草稿：只取编辑器会改的标题、摘要、正文与字段，其余（状态、slug、作者……）沿用当前内容。</summary>
    private static ContentDraft ApplyAutosave(ContentDraft draft, ContentWriteRequest body)
    {
        return draft with
        {
            Title = body.Title ?? draft.Title,
            Excerpt = body.Excerpt ?? draft.Excerpt,
            Body = body.Body ?? (body.Text is { } text ? BlockTree.FromText(text) : draft.Body),
            Fields = body.Fields is { } fields ? JsonFields.ToDictionary(fields) : draft.Fields,
            CustomFields = body.CustomFields is { } customFields ? customFields.ToDictionary(static pair => pair.Key, static pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal) : draft.CustomFields,
            // 传入编辑基准版本号（含初始版本 0）时在存储层持锁校验，拦截正式保存后迟到的旧自动保存；旧客户端省略时用 -1 沿用原行为。
            Version = body.Version ?? -1,
        };
    }

    private static bool HasEditorFields(JsonObject response) => response.ContainsKey("password") || response.ContainsKey("customFields");

    private static bool NeedsPublish(string status) => status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private;

    private static bool SitePageQuickEdit(HttpContext http, string type) =>
        type == "page" && http.Request.Query["context"] == "site-quick-edit";

    private static async Task<bool> CanQuickEditTemplateAsync(ISiteOptions site, long id, CancellationToken cancellationToken)
    {
        var reading = await site.ReadingAsync(cancellationToken);
        return reading.PostsPageId != id && (reading.FrontPage != FrontPageMode.Page || reading.FrontPageId != id);
    }

    private static async Task<bool> ValidQuickParentAsync(IContentStore contents, IContentAuthorizer authorizer, HttpContext http,
        long id, long parentId, CancellationToken cancellationToken)
    {
        var seen = new HashSet<long> { id };
        var parent = await contents.GetAsync(parentId, cancellationToken);
        if (parent is not { Type: "page" } || parent.Status == ContentStatus.Trashed ||
            !await authorizer.CanAsync(http.User, ContentOperation.Read, parent, cancellationToken))
        {
            return false;
        }

        while (parent is not null)
        {
            if (!seen.Add(parent.Id))
            {
                return false;
            }
            parent = parent.ParentId is { } ancestor ? await contents.GetAsync(ancestor, cancellationToken) : null;
        }
        return true;
    }

    private static IResult Denied(HttpContext http, IContentAuthorizer authorizer, ContentOperation operation, Content content, IStringLocalizer translator) =>
        RequestIdentity.IsAuthenticated(http.User)
            ? CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, operation, content.Type, content))
            : CapabilityEndpointExtensions.Unauthenticated();

    private static ContentOrder ParseOrder(string? value) => value?.ToLowerInvariant() switch
    {
        "published_asc" or "oldest" => ContentOrder.PublishedAscending,
        "updated_desc" or "updated" => ContentOrder.UpdatedDescending,
        "updated_asc" => ContentOrder.UpdatedAscending,
        "title" or "title_asc" => ContentOrder.TitleAscending,
        "title_desc" => ContentOrder.TitleDescending,
        "sort" or "sort_order" => ContentOrder.SortOrder,
        "sort_desc" or "sort_order_desc" => ContentOrder.SortOrderDescending,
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
