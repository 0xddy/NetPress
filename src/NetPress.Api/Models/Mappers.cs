using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Media;
using NetPress.Menus;
using NetPress.Routing;
using NetPress.Search;
using NetPress.Users;

namespace NetPress.Api.Models;

/// <summary>领域对象 → 响应 DTO。</summary>
public static class Mappers
{
    /// <summary>术语。</summary>
    /// <param name="term">术语。</param>
    /// <param name="router">固定链接。</param>
    /// <returns>DTO。</returns>
    public static TermResponse ToResponse(Term term, IPermalinkRouter router)
    {
        ArgumentNullException.ThrowIfNull(term);
        ArgumentNullException.ThrowIfNull(router);
        return new TermResponse(term.Id, term.Uid, term.Taxonomy, term.Name, term.Slug, term.Description, term.ParentId, JsonFields.ToNode(term.Fields), term.Count, router.TermArchiveFor(term.Taxonomy, term.Slug), term.CreatedAt, term.UpdatedAt, term.Version);
    }

    /// <summary>用户。</summary>
    /// <param name="user">用户。</param>
    /// <param name="router">固定链接。</param>
    /// <param name="includeEmail">是否带邮箱（本人与能管理用户的人）。</param>
    /// <returns>DTO。</returns>
    public static UserResponse ToResponse(User user, IPermalinkRouter router, bool includeEmail)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(router);
        return includeEmail
            ? new UserResponse(user.Id, user.UserName, user.Email, user.DisplayName, user.Slug, user.Bio, user.Website, user.AvatarMediaId, JsonFields.ToNode(user.Fields), user.Roles, user.IsLockedOut, router.AuthorArchiveFor(user.Slug), user.CreatedAt, user.UpdatedAt, user.Version)
            : new UserResponse(user.Id, user.UserName, null, user.DisplayName, user.Slug, user.Bio, user.Website, user.AvatarMediaId, new JsonObject(), [], false, router.AuthorArchiveFor(user.Slug), user.CreatedAt, user.UpdatedAt, user.Version);
    }

    /// <summary>令牌。</summary>
    /// <param name="token">令牌。</param>
    /// <returns>DTO。</returns>
    public static TokenResponse ToResponse(AccessToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return new TokenResponse(token.Id, token.Name, token.Prefix, token.Scopes, token.ExpiresAt, token.LastUsedAt, token.CreatedAt, token.RevokedAt);
    }

    /// <summary>媒体。</summary>
    /// <param name="item">媒体。</param>
    /// <param name="media">媒体库（算派生尺寸的地址）。</param>
    /// <param name="router">固定链接路由器（附件页地址 <c>link</c>）；没有就不给。</param>
    /// <returns>DTO。</returns>
    public static MediaResponse ToResponse(MediaItem item, IMediaLibrary media, Routing.IPermalinkRouter? router = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(media);
        var variants = new Dictionary<string, MediaVariantResponse>(StringComparer.Ordinal);
        foreach (var (name, variant) in item.Variants)
        {
            variants[name] = new MediaVariantResponse(media.UrlFor(item, name), variant.Width, variant.Height);
        }

        return new MediaResponse(item.Id, item.Uid, item.Title, item.Alt, item.Caption, item.FileName, item.Path, item.MimeType, item.Size, item.Width, item.Height, item.Url, item.AuthorId, item.CreatedAt, item.AttachedTo, item.CanRestore, variants)
        {
            CommentsOpen = item.CommentsOpen,
            AnimatedVideoUrl = item.AnimatedVideoUrl,
            AnimatedVideoPosterUrl = item.AnimatedVideoPosterUrl,
            Description = item.Description,
            Artist = item.Artist,
            Album = item.Album,
            Year = item.Year,
            TrackNumber = item.TrackNumber,
            Genre = item.Genre,
            DurationSeconds = item.DurationSeconds,
            Artwork = item.Artwork is { } art ? new MediaArtworkResponse { Id = art.Id, Url = art.Url, Alt = art.Alt, Width = art.Width, Height = art.Height } : null,
            Link = router is not null && item.Slug.Length > 0 ? router.PermalinkFor(MediaContentType.Name, item.Slug) : null,
        };
    }

    /// <summary>评论。</summary>
    /// <param name="comment">评论。</param>
    /// <param name="replies">回复；平铺列表给 <see langword="null"/>。</param>
    /// <returns>DTO。</returns>
    public static CommentResponse ToResponse(Comment comment, IReadOnlyList<CommentResponse>? replies = null)
    {
        ArgumentNullException.ThrowIfNull(comment);
        return new CommentResponse(comment.Id, comment.ContentId, comment.ParentId, comment.UserId, comment.AuthorName, comment.AuthorUrl, comment.Body, comment.Status, comment.CreatedAt, comment.UpdatedAt, comment.Version, replies);
    }

    /// <summary>评论（平铺）；给能审核的人时另带作者邮箱、IP 与浏览器用户代理。</summary>
    /// <param name="comment">评论。</param>
    /// <param name="includePrivate">调用方有 <c>comments:moderate</c>。</param>
    /// <returns>DTO。</returns>
    public static CommentResponse ToResponse(Comment comment, bool includePrivate)
    {
        var response = ToResponse(comment);
        return includePrivate
            ? response with { AuthorEmail = Blank(comment.AuthorEmail), AuthorIp = Blank(comment.AuthorIp), AuthorUserAgent = Blank(comment.AuthorUserAgent) }
            : response;

        static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>评论树。</summary>
    /// <param name="node">节点。</param>
    /// <returns>DTO。</returns>
    public static CommentResponse ToResponse(CommentNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return ToResponse([node], 10)[0];
    }

    /// <summary>迭代转换评论树；超过显示嵌套上限的回复平铺，避免递归映射及 JSON 深度溢出。</summary>
    /// <param name="nodes">顶层评论。</param>
    /// <param name="maxDepth">讨论设置的显示层数，1–10。</param>
    /// <returns>保留全部评论的有界嵌套 DTO。</returns>
    public static IReadOnlyList<CommentResponse> ToResponse(IReadOnlyList<CommentNode> nodes, int maxDepth)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        maxDepth = Math.Clamp(maxDepth, 1, 10);
        var result = new List<CommentResponse>();
        var pending = new Stack<(CommentNode Node, int Depth, List<CommentResponse> Target)>();
        foreach (var node in nodes.Reverse())
            pending.Push((node, 1, result));
        var visited = new HashSet<long>();
        while (pending.TryPop(out var item))
        {
            if (!visited.Add(item.Node.Comment.Id))
                continue;
            var replies = new List<CommentResponse>();
            item.Target.Add(ToResponse(item.Node.Comment, replies));
            var target = item.Depth < maxDepth ? replies : item.Target;
            foreach (var reply in item.Node.Replies.Reverse())
                pending.Push((reply, Math.Min(item.Depth + 1, maxDepth), target));
        }
        return result;
    }

    /// <summary>菜单。</summary>
    /// <param name="menu">菜单。</param>
    /// <returns>DTO。</returns>
    public static MenuResponse ToResponse(Menu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        return new MenuResponse(
            menu.Id,
            menu.Name,
            menu.Slug,
            menu.Locations,
            [.. menu.Items.Select(static i => new MenuItemResponse(i.Id, i.ParentId, i.SortOrder, i.Kind, i.TargetId, i.Url, i.Label, i.TitleAttribute, i.OpenInNewTab, i.CssClasses, i.Rel, i.Description, JsonFields.ToNode(i.Fields)))],
            menu.CreatedAt,
            menu.UpdatedAt,
            menu.Version);
    }

    /// <summary>解析后的菜单项。</summary>
    /// <param name="item">菜单项。</param>
    /// <returns>DTO。</returns>
    public static ResolvedMenuItemResponse ToResponse(ResolvedMenuItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new ResolvedMenuItemResponse(
            item.Item.Id,
            item.Label,
            item.Url,
            item.Item.Kind,
            item.ObjectName,
            item.Item.TitleAttribute,
            item.Item.OpenInNewTab,
            item.Item.CssClasses,
            item.Item.Rel,
            item.Item.Description,
            [.. item.Children.Select(ToResponse)]);
    }

    /// <summary>修订。</summary>
    /// <param name="revision">修订。</param>
    /// <returns>DTO。</returns>
    public static RevisionResponse ToResponse(Revision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);
        return new RevisionResponse(revision.Id, revision.ContentId, revision.Kind.ToString().ToLowerInvariant(), revision.AuthorId, revision.Title, revision.Excerpt, revision.Body, JsonFields.ToNode(revision.Fields), revision.CreatedAt) { CustomFields = revision.CustomFields };
    }

    /// <summary>任务。</summary>
    /// <param name="job">任务。</param>
    /// <returns>DTO。</returns>
    public static JobResponse ToResponse(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new JobResponse(job.Id, job.PluginId, job.Type, job.UniqueKey, job.RunAt, job.Attempts, job.MaxAttempts, job.Status, job.LeaseUntil, job.LastError, job.CreatedAt, job.CompletedAt);
    }

    /// <summary>搜索命中。</summary>
    /// <param name="content">内容。</param>
    /// <param name="router">固定链接。</param>
    /// <returns>DTO。</returns>
    public static SearchHit ToHit(Content content, IPermalinkRouter router)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(router);
        return new SearchHit(content.Id, content.Type, content.Title, content.Slug, content.IsProtected ? null : content.Excerpt, router.PermalinkFor(content), content.PublishedAt);
    }

    /// <summary>搜索命中（经 <see cref="SearchHooks.Hit"/> 脱敏后的文本载荷）。</summary>
    /// <param name="content">内容。</param>
    /// <param name="text">展示文本载荷。</param>
    /// <param name="router">固定链接。</param>
    /// <returns>DTO。</returns>
    public static SearchHit ToHit(Content content, SearchHitText text, IPermalinkRouter router)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(router);
        return new SearchHit(content.Id, content.Type, text.Title, content.Slug, text.Excerpt, router.PermalinkFor(content), content.PublishedAt)
        {
            Snippet = text.Snippet,
        };
    }

    /// <summary>菜单请求体 → 草稿。</summary>
    /// <param name="draft">底稿。</param>
    /// <param name="body">请求体。</param>
    /// <returns>草稿。</returns>
    public static MenuDraft Apply(MenuDraft draft, MenuWriteRequest body)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(body);
        return draft with
        {
            Name = body.Name ?? draft.Name,
            Slug = body.Slug ?? draft.Slug,
            Locations = body.Locations ?? draft.Locations,
            Items = body.Items is { } items ? [.. items.Select(ToDraft)] : draft.Items,
            Version = body.Version ?? draft.Version,
        };
    }

    private static MenuItemDraft ToDraft(MenuItemWriteRequest item) => new(item.Kind)
    {
        Id = item.Id,
        Label = item.Label,
        TargetId = item.TargetId,
        Url = item.Url,
        TitleAttribute = item.TitleAttribute,
        OpenInNewTab = item.OpenInNewTab ?? false,
        CssClasses = item.CssClasses,
        Rel = item.Rel,
        Description = item.Description,
        Fields = JsonFields.ToDictionary(item.Fields),
        Children = item.Children is { } children ? [.. children.Select(ToDraft)] : [],
    };
}

/// <summary>要内嵌的关联（<c>include=author,terms,featured</c>）。</summary>
/// <param name="Author">作者。</param>
/// <param name="Terms">术语对象。</param>
/// <param name="Featured">特色图。</param>
public readonly record struct IncludeSet(bool Author, bool Terms, bool Featured)
{
    /// <summary>什么都不带。</summary>
    public static IncludeSet None => default;

    /// <summary>从查询串解析。</summary>
    /// <param name="value">逗号分隔。</param>
    /// <returns>集合。</returns>
    public static IncludeSet Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return None;
        }

        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new IncludeSet(parts.Contains("author", StringComparer.OrdinalIgnoreCase), parts.Contains("terms", StringComparer.OrdinalIgnoreCase), parts.Contains("featured", StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>内容 → 响应 JSON（<see cref="JsonObject"/>，让 <c>Api.ContentResponse</c> 钩子能改），关联批量取。请求作用域。</summary>
public sealed class ContentJson
{
    private readonly IPermalinkRouter _router;
    private readonly IHooks _hooks;
    private readonly IUserDirectory _users;
    private readonly ITermStore _terms;
    private readonly IMediaLibrary _media;
    private readonly IContentAuthorizer _authorizer;
    private readonly IContentPasswordGate? _passwordGate;

    /// <summary>创建。</summary>
    /// <param name="router">固定链接。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="media">媒体库。</param>
    /// <param name="authorizer">内容授权（密码保护的内容：能编辑的人才看得到正文）。</param>
    /// <param name="passwordGate">密码保护的门（看请求有没有输过密码 / 带 <c>?password=</c>）；没有就只认能不能编辑。</param>
    public ContentJson(IPermalinkRouter router, IHooks hooks, IUserDirectory users, ITermStore terms, IMediaLibrary media, IContentAuthorizer authorizer, IContentPasswordGate? passwordGate = null)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(authorizer);
        _router = router;
        _hooks = hooks;
        _users = users;
        _terms = terms;
        _media = media;
        _authorizer = authorizer;
        _passwordGate = passwordGate;
    }

    /// <summary>一条。</summary>
    /// <param name="content">内容。</param>
    /// <param name="include">要内嵌的关联。</param>
    /// <param name="http">请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>JSON。</returns>
    public async Task<JsonObject> WriteAsync(Content content, IncludeSet include, HttpContext http, CancellationToken cancellationToken)
    {
        var json = (await WriteAsync([content], include, http, cancellationToken))[0];
        if (http.Request.Query["revisionCount"] == "1" &&
            http.RequestServices.GetRequiredService<IContentTypeRegistry>().Find(content.Type)?.Has(ContentFeature.Revisions) == true &&
            await _authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
        {
            json["revisionCount"] = await http.RequestServices.GetRequiredService<IContentStore>().CountRevisionsAsync(content.Id, cancellationToken);
        }
        return json;
    }

    /// <summary>一批（关联各一条批量查询）。</summary>
    /// <param name="items">内容。</param>
    /// <param name="include">要内嵌的关联。</param>
    /// <param name="http">请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>JSON 列表。</returns>
    public async Task<IReadOnlyList<JsonObject>> WriteAsync(IReadOnlyList<Content> items, IncludeSet include, HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(http);
        var authors = include.Author ? await _users.ForIdsAsync([.. items.Where(static c => c.AuthorId is not null).Select(static c => c.AuthorId!.Value).Distinct()], cancellationToken) : null;
        var termIds = items.Where(c => include.Terms || (c.Type == "post" && c.Terms.ContainsKey(PostFormats.Taxonomy))).Select(static c => c.Id).ToArray();
        var terms = termIds.Length > 0 ? await _terms.ForContentsAsync(termIds, cancellationToken) : null;
        var media = include.Featured ? await _media.ForIdsAsync([.. items.Where(static c => c.FeaturedMediaId is not null).Select(static c => c.FeaturedMediaId!.Value).Distinct()], cancellationToken) : null;

        var result = new List<JsonObject>(items.Count);
        var queryPassword = http.Request.Query["password"].ToString();
        foreach (var content in items)
        {
            // 密码保护（同 WordPress REST）：能编辑的人、输过密码的（cookie）或带 ?password= 的看得到正文与摘要，其余只给 protected: true
            var canEdit = await _authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken);
            var unlocked = !content.IsProtected || canEdit || (_passwordGate is not null && (_passwordGate.Matches(content, queryPassword) || !_passwordGate.IsLocked(content)));
            var json = new JsonObject
            {
                ["id"] = content.Id,
                ["uid"] = content.Uid,
                ["type"] = content.Type,
                ["status"] = content.Status,
                ["slug"] = content.Slug,
                ["title"] = content.Title,
                ["excerpt"] = unlocked ? content.Excerpt : null,
                ["body"] = JsonSerializer.SerializeToNode(unlocked ? content.Body : BlockTree.Empty, BlockTreeJsonContext.Default.BlockTree),
                ["protected"] = content.IsProtected,
                ["sticky"] = content.Sticky,
                ["commentsOpen"] = content.CommentsOpen,
                ["fields"] = unlocked ? JsonFields.ToNode(content.Fields) : new JsonObject(),
                ["terms"] = JsonFields.TermsToNode(content.Terms),
                ["featuredMediaId"] = content.FeaturedMediaId,
                ["featuredImageUrl"] = content.FeaturedImageUrl,
                ["featuredImageAlt"] = content.FeaturedImageAlt,
                ["authorId"] = content.AuthorId,
                ["parentId"] = content.ParentId,
                ["sortOrder"] = content.SortOrder,
                ["template"] = content.Template,
                ["locale"] = content.Locale,
                ["publishedAt"] = content.PublishedAt,
                ["createdAt"] = content.CreatedAt,
                ["updatedAt"] = content.UpdatedAt,
                ["version"] = content.Version,
                ["url"] = _router.PermalinkFor(content),
            };
            if (canEdit)
            {
                json["password"] = content.Password;   // 只给能编辑的人（编辑页回填）
                json["customFields"] = new JsonObject(content.CustomFields.Select(static pair => new KeyValuePair<string, JsonNode?>(pair.Key,
                    new JsonArray(pair.Value.Select(static value => (JsonNode?)JsonValue.Create(value)).ToArray()))));
            }
            if (authors is not null && content.AuthorId is { } authorId && authors.TryGetValue(authorId, out var author))
            {
                json["author"] = JsonSerializer.SerializeToNode(Mappers.ToResponse(author, _router, includeEmail: false), ApiJsonContext.Default.UserResponse);
            }

            if (content.Type == "post")
            {
                var formats = terms?.GetValueOrDefault(content.Id)?.GetValueOrDefault(PostFormats.Taxonomy);
                json["format"] = PostFormats.FromSlug(formats is { Count: > 0 } ? formats[0].Slug : null);
            }
            if (include.Terms && terms is not null && terms.TryGetValue(content.Id, out var byTaxonomy))
            {
                var node = new JsonObject();
                foreach (var (taxonomy, list) in byTaxonomy)
                {
                    node[taxonomy] = new JsonArray([.. list.Select(t => JsonSerializer.SerializeToNode(Mappers.ToResponse(t, _router), ApiJsonContext.Default.TermResponse))]);
                }

                json["termDetails"] = node;
            }

            if (media is not null && content.FeaturedMediaId is { } mediaId && media.TryGetValue(mediaId, out var item))
            {
                json["featuredMedia"] = JsonSerializer.SerializeToNode(Mappers.ToResponse(item, _media), ApiJsonContext.Default.MediaResponse);
            }

            result.Add(await _hooks.ApplyAsync(ApiHooks.ContentResponse.For(content.Type), json, new ContentResponseArgs(content, http), cancellationToken));
        }

        return result;
    }
}
