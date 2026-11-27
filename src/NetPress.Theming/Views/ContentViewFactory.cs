using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Theming.Views;

/// <summary>把内容批量变成模板视图：术语、作者、特色图、评论数各一条批量查询。页面渲染器与 <c>{% query %}</c> 标签共用。请求作用域。</summary>
public sealed class ContentViewFactory
{
    private readonly IHooks _hooks;
    private readonly IBlockRenderer _blocks;
    private readonly IPermalinkRouter _router;
    private readonly IContentTypeRegistry _types;
    private readonly ITermStore _terms;
    private readonly IUserDirectory _users;
    private readonly IMediaLibrary _media;
    private readonly ICommentStore _comments;
    private readonly IContentPasswordGate? _passwordGate;
    private readonly ISiteOptions? _siteOptions;
    private readonly IContentStore? _contents;
    private readonly TimeProvider _time;
    private readonly ICommentPendingAccess? _pendingAccess;
    private readonly ICurrentUser? _currentUser;
    private readonly IContentAuthorizer? _authorizer;
    private readonly IFeaturedImageResolver? _featuredImages;

    /// <summary>创建工厂。</summary>
    /// <param name="hooks">钩子。</param>
    /// <param name="blocks">区块渲染。</param>
    /// <param name="router">固定链接。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="media">媒体库。</param>
    /// <param name="comments">评论存储。</param>
    /// <param name="passwordGate">密码保护的门；没有（命令行、任务）时密码保护的内容一律当锁着。</param>
    /// <param name="siteOptions">站点选项（「讨论」设置的自动关闭天数）；没有就不自动关闭。</param>
    /// <param name="time">时钟（算自动关闭）。</param>
    /// <param name="contents">内容存储（附件页取「上传至」的那条内容）；没有就不给父内容。</param>
    /// <param name="pendingAccess">本人待审读取凭据及同文章的链接保留。</param>
    /// <param name="currentUser">当前用户（核对非公开父内容的可见性）。</param>
    /// <param name="authorizer">内容授权器（核对非公开父内容的可见性）。</param>
    /// <param name="featuredImages">特色图解析器（解析本地媒体、外部链接与公共特色图钩子）。</param>
    public ContentViewFactory(IHooks hooks, IBlockRenderer blocks, IPermalinkRouter router, IContentTypeRegistry types, ITermStore terms, IUserDirectory users, IMediaLibrary media, ICommentStore comments, IContentPasswordGate? passwordGate = null, ISiteOptions? siteOptions = null, TimeProvider? time = null, IContentStore? contents = null, ICommentPendingAccess? pendingAccess = null, ICurrentUser? currentUser = null, IContentAuthorizer? authorizer = null, IFeaturedImageResolver? featuredImages = null)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(comments);
        _hooks = hooks;
        _blocks = blocks;
        _router = router;
        _types = types;
        _terms = terms;
        _users = users;
        _media = media;
        _comments = comments;
        _passwordGate = passwordGate;
        _siteOptions = siteOptions;
        _contents = contents;
        _time = time ?? TimeProvider.System;
        _pendingAccess = pendingAccess;
        _currentUser = currentUser;
        _authorizer = authorizer;
        _featuredImages = featuredImages;
    }

    /// <summary>一批内容的视图（顺序不变），关联已填好。</summary>
    /// <param name="items">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>视图。</returns>
    public Task<List<ContentView>> CreateAsync(IReadOnlyList<Content> items, CancellationToken cancellationToken = default) =>
        CreateAsync(items, addCacheTag: null, cancellationToken);

    /// <summary>一批内容的视图（顺序不变），关联已填好，并向调用方透传特色图解析登记的缓存标签。</summary>
    /// <param name="items">内容。</param>
    /// <param name="addCacheTag">缓存标签收集回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>视图。</returns>
    public async Task<List<ContentView>> CreateAsync(IReadOnlyList<Content> items, Action<string>? addCacheTag, CancellationToken cancellationToken = default)
    {
        var autoCloseDays = _siteOptions is null ? 0 : (await _siteOptions.DiscussionAsync(cancellationToken)).AutoCloseDays;

        ArgumentNullException.ThrowIfNull(items);
        var views = items.Select(c => new ContentView(c, _hooks, _blocks, _router.PermalinkFor(c))).ToList();
        // 密码保护：锁着的那几条正文换成密码表单、摘要换成提示；没有请求（命令行、任务）时一律算锁着
        for (var i = 0; i < views.Count; i++)
        {
            if (items[i].IsProtected && (_passwordGate is null || _passwordGate.IsLocked(items[i])))
            {
                views[i].Protected = true;
                views[i].PasswordForm = _passwordGate?.PasswordForm(items[i]) ?? Html.Empty;
            }
        }
        if (views.Count == 0)
        {
            return views;
        }

        var ids = items.Select(static c => c.Id).Distinct().ToList();
        var byContent = await _terms.ForContentsAsync(ids, cancellationToken);
        var authorIds = items.Where(static c => c.AuthorId is not null).Select(static c => c.AuthorId!.Value).Distinct().ToList();
        var authors = authorIds.Count == 0 ? new Dictionary<long, User>() : await _users.ForIdsAsync(authorIds, cancellationToken);
        IReadOnlyList<FeaturedImage?> featuredImages;
        if (_featuredImages is not null)
        {
            featuredImages = await _featuredImages.ResolveManyAsync(items, new FeaturedImageResolveOptions { AddCacheTag = addCacheTag }, cancellationToken);
        }
        else
        {
            var mediaIds = items.Where(static c => c.FeaturedMediaId is not null).Select(static c => c.FeaturedMediaId!.Value).Distinct().ToList();
            var media = mediaIds.Count == 0 ? new Dictionary<long, MediaItem>() : await _media.ForIdsAsync(mediaIds, cancellationToken);
            var resolved = new FeaturedImage?[items.Count];
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                var loaded = item.FeaturedMediaId is { } id ? media.GetValueOrDefault(id) : null;
                resolved[index] = FeaturedImage.From(item, loaded, _media.UrlFor);
            }

            featuredImages = resolved;
        }
        var counts = await _comments.CountsAsync(ids, cancellationToken);
        // 附件页：媒体类型的内容带上文件信息（列表里一般没有媒体，这一步通常是空的），父内容按去重 ID 一次批量读取
        var attachmentIds = items.Where(static c => c.Type == MediaContentType.Name).Select(static c => c.Id).Distinct().ToList();
        var attachments = attachmentIds.Count == 0 ? new Dictionary<long, MediaItem>() : await _media.ForIdsAsync(attachmentIds, cancellationToken);
        var attachmentParents = new Dictionary<long, Content>();
        if (attachments.Count > 0 && _contents is not null)
        {
            var parentIds = attachments.Values.Where(static file => file.AttachedTo is not null).Select(static file => file.AttachedTo!.Value).Distinct().ToList();
            foreach (var batch in parentIds.Chunk(ContentQuery.MaxPageSize))
            {
                var loaded = await _contents.QueryAsync(new ContentQuery { Ids = batch, PageSize = batch.Length, NoCache = true }, cancellationToken);
                foreach (var parent in loaded.Items)
                {
                    attachmentParents[parent.Id] = parent;
                }
            }
        }

        for (var i = 0; i < views.Count; i++)
        {
            var content = items[i];
            var view = views[i];
            if (content.Type == "post")
                view.Format = PostFormats.Standard;
            if (byContent.TryGetValue(content.Id, out var byTaxonomy))
            {
                foreach (var (taxonomy, terms) in byTaxonomy)
                {
                    view.Terms[taxonomy] = [.. terms.Select(TermViewOf)];
                    if (content.Type == "post" && taxonomy == PostFormats.Taxonomy && terms.Count > 0)
                        view.Format = PostFormats.FromSlug(terms[0].Slug);
                }
            }

            if (content.AuthorId is { } authorId && authors.TryGetValue(authorId, out var author))
            {
                view.Author = AuthorViewOf(author);
            }

            if (featuredImages[i] is { } featured)
            {
                view.FeaturedImage = ImageViewOf(featured);
            }

            if (attachments.TryGetValue(content.Id, out var file))
            {
                var parent = file.AttachedTo is { } parentId ? attachmentParents.GetValueOrDefault(parentId) : null;
                view.Attachment = await BuildAttachmentViewAsync(file, parent, cancellationToken);
            }

            view.CommentCount = counts.GetValueOrDefault(content.Id);
            view.CommentsOpen = content.CommentsOpen && _types.Find(content.Type)?.Supports.HasFlag(ContentFeature.Comments) == true && !CommentRules.IsAutoClosed(content, autoCloseDays, _time);
        }

        return views;
    }

    /// <summary>
    /// 某条内容的评论区：已通过及受信本人待审评论按「讨论」设置排序（<c>NewestFirst</c> 只换顶级评论的顺序，回复照时间）、
    /// 按 <c>CommentsPerPage</c> 分页（地址里的 <c>?cpage=</c>，同 WordPress）、填头像，并解析 <c>?replytocom=</c>。
    /// 调用者须先验证所属内容访问与密码；页面入口复用已解析的视图，独立表单使用密码门，避免重复读取整篇正文。
    /// </summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="path">内容的路径（分页链接与「取消回复」用）。</param>
    /// <param name="page">第几页评论（<c>cpage</c>）；0 使用站点默认页，显式正数保留传统主题的原生越界遍历。</param>
    /// <param name="replyTo">正在回复哪条（<c>replytocom</c>）；不在本页或层数不够就当没有。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>评论区视图。</returns>
    public async Task<CommentsView> CommentsAsync(long contentId, string path, int page = 0, long? replyTo = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        path = _pendingAccess?.Preserve(path, contentId) ?? path;
        var discussion = _siteOptions is null ? new DiscussionSettings() : await _siteOptions.DiscussionAsync(cancellationToken);
        var threadDepth = CommentRules.ThreadDepth(discussion);
        var requestedPage = page > 0 ? page : discussion.DefaultLastPage ? int.MaxValue : 1;
        List<CommentNode> top;
        PaginationView? pagination = null;
        if (_comments is ICommentThreadStore threads)
        {
            var result = await threads.QueryThreadAsync(new CommentThreadQuery(contentId, requestedPage,
                discussion.Paginate ? discussion.CommentsPerPage : 0, discussion.NewestFirst ? CommentOrder.NewestFirst : CommentOrder.OldestFirst)
            { ChronologicalPages = true, Threaded = threadDepth > 1, IncludeOwnPending = true, IncludeOrphans = true, ClampPage = page <= 0 }, cancellationToken).ConfigureAwait(false);
            top = [.. result.Items];
            if (result.PageSize > 0)
            {
                pagination = PageOf(result.Page, result.PageSize, result.Total);
            }
        }
        else
        {
            // 旧插件存储仍按原契约回退；内置存储不会读取其他评论页的正文。
            var tree = await _comments.TreeAsync(contentId, cancellationToken);
            top = [.. tree];
            if (threadDepth == 1)
            {
                var flat = new List<CommentNode>();
                var pendingNodes = new Stack<CommentNode>(tree.Reverse());
                while (pendingNodes.TryPop(out var node))
                {
                    flat.Add(new CommentNode(node.Comment, []));
                    foreach (var child in node.Replies)
                        pendingNodes.Push(child);
                }
                top = [.. flat.OrderBy(node => node.Comment.CreatedAt).ThenBy(node => node.Comment.Id)];
            }
            if (discussion.Paginate && discussion.CommentsPerPage > 0)
            {
                var size = discussion.CommentsPerPage;
                var current = Math.Clamp(requestedPage, 1, Math.Max((int)Math.Ceiling(top.Count / (double)size), 1));
                pagination = PageOf(current, size, top.Count);
                top = [.. top.Skip((current - 1) * size).Take(size)];
            }
            if (discussion.NewestFirst)
                top.Reverse();
        }

        PaginationView PageOf(int current, int size, int total)
        {
            var pages = Math.Max((int)Math.Ceiling(total / (double)size), 1);
            return new PaginationView
            {
                Page = current,
                PageSize = size,
                Total = total,
                TotalPages = pages,
                PrevUrl = current > 1 ? CommentPageUrl(path, current - 1, discussion.DefaultLastPage) : null,
                NextUrl = current < pages ? CommentPageUrl(path, current + 1, discussion.DefaultLastPage) : null
            };
        }

        // 头像：本页的用户和媒体各一次批量查询；自定义头像优先，其余使用讨论设置。
        var avatars = new Dictionary<long, string>();
        IReadOnlyDictionary<long, User>? avatarUsers = null;
        if (discussion.ShowAvatars)
        {
            var userIds = new List<long>();
            Collect(top, userIds);
            if (userIds.Count > 0)
            {
                var users = await _users.ForIdsAsync([.. userIds.Distinct()], cancellationToken);
                avatarUsers = users;
                var avatarIds = users.Values.Where(static u => u.AvatarMediaId is not null).Select(static u => u.AvatarMediaId!.Value).Distinct().ToList();
                var items = avatarIds.Count == 0 ? new Dictionary<long, MediaItem>() : await _media.ForIdsAsync(avatarIds, cancellationToken);
                foreach (var (id, user) in users)
                {
                    if (user.AvatarMediaId is { } avatarId && items.TryGetValue(avatarId, out var item))
                    {
                        avatars[id] = item.Variants.ContainsKey(ImageSizes.Thumbnail) ? _media.UrlFor(item, ImageSizes.Thumbnail) : _media.UrlFor(item);
                    }
                }
            }
        }

        var views = new List<CommentView>();
        var pending = new Stack<(CommentNode Node, int Depth, List<CommentView> Target)>();
        foreach (var node in top.AsEnumerable().Reverse())
            pending.Push((node, 1, views));
        var visited = new HashSet<long>();
        while (pending.TryPop(out var item))
        {
            if (!visited.Add(item.Node.Comment.Id))
                continue;
            var view = Convert(item.Node, item.Depth);
            item.Target.Add(view);
            // 达到讨论嵌套上限后继续显示回复，但与上限项平铺，避免导入深链递归耗尽堆栈。
            var target = item.Depth < threadDepth ? view.Replies : item.Target;
            foreach (var reply in item.Node.Replies.Reverse())
                pending.Push((reply, Math.Min(item.Depth + 1, threadDepth), target));
        }
        return new CommentsView
        {
            Items = views,
            HasPending = Flatten(views).Any(static value => value.IsPending),
            Pagination = pagination,
            ShowAvatars = discussion.ShowAvatars,
            RequireLogin = discussion.RequireLogin,
            RequireNameEmail = discussion.RequireNameEmail,
            ThreadDepth = threadDepth,
            CancelReplyUrl = CommentPageUrl(path, pagination?.Page ?? 0, discussion.DefaultLastPage),
            ReplyTo = replyTo is { } replyId ? Flatten(views).FirstOrDefault(c => c.Id == replyId && c.CanReply) : null,
        };

        static void Collect(IReadOnlyList<CommentNode> nodes, List<long> ids)
        {
            var pending = new Stack<CommentNode>(nodes.Reverse());
            var visited = new HashSet<long>();
            while (pending.TryPop(out var node))
            {
                if (!visited.Add(node.Comment.Id))
                    continue;
                if (node.Comment.UserId is { } userId)
                {
                    ids.Add(userId);
                }

                foreach (var reply in node.Replies.Reverse())
                    pending.Push(reply);
            }
        }

        static IEnumerable<CommentView> Flatten(IReadOnlyList<CommentView> views)
        {
            var pending = new Stack<CommentView>(views.Reverse());
            var visited = new HashSet<long>();
            while (pending.TryPop(out var view))
            {
                if (!visited.Add(view.Id))
                    continue;
                yield return view;
                foreach (var reply in view.Replies.AsEnumerable().Reverse())
                    pending.Push(reply);
            }
        }

        CommentView Convert(CommentNode node, int depth)
        {
            var canReply = depth < threadDepth;
            return new CommentView
            {
                Id = node.Comment.Id,
                ParentId = node.Comment.ParentId,
                AuthorName = node.Comment.AuthorName,
                AuthorUrl = node.Comment.AuthorUrl,
                AvatarUrl = AvatarFor(node.Comment),
                IsByUser = node.Comment.UserId is not null,
                IsPending = node.Comment.Status == CommentStatus.Pending,
                Body = new Html(node.Comment.Body),
                CreatedAt = node.Comment.CreatedAt,
                Depth = depth,
                CanReply = canReply,
                ReplyUrl = canReply ? ReplyUrlFor(path, pagination?.Page ?? 0, node.Comment.Id, discussion.DefaultLastPage) : null,
            };
        }

        string? AvatarFor(Comment comment)
        {
            if (!discussion.ShowAvatars)
                return null;
            if (comment.UserId is { } userId && avatars.TryGetValue(userId, out var url))
                return url;
            var user = comment.UserId is { } id ? avatarUsers?.GetValueOrDefault(id) : null;
            return GravatarUrl.Create(GravatarUrl.EmailHash(user?.Email ?? comment.AuthorEmail), user?.DisplayName ?? comment.AuthorName, 48, discussion);
        }
    }

    /// <summary>术语视图。</summary>
    /// <param name="term">术语。</param>
    /// <returns>视图。</returns>
    public TermView TermViewOf(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return new TermView
        {
            Id = term.Id,
            Name = term.Name,
            Slug = term.Slug,
            Taxonomy = term.Taxonomy,
            Url = _router.TermArchiveFor(term.Taxonomy, term.Slug) ?? "",
            Description = term.Description,
            Count = term.Count,
            ParentId = term.ParentId,
            Fields = term.Fields.ToDictionary(static f => f.Key, static f => JsonValues.ToObject(f.Value), StringComparer.Ordinal),
        };
    }

    /// <summary>作者视图。</summary>
    /// <param name="user">用户。</param>
    /// <returns>视图。</returns>
    public AuthorView AuthorViewOf(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new AuthorView
        {
            Id = user.Id,
            DisplayName = user.DisplayName,
            Slug = user.Slug,
            Url = _router.AuthorArchiveFor(user.Slug),
            Bio = user.Bio,
        };
    }

    /// <summary>附件视图：文件信息加「上传至」的可见父内容（未公开或受密码保护的父内容仅对有权访问者展示）。</summary>
    /// <param name="item">媒体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>视图。</returns>
    public async Task<AttachmentView> AttachmentViewOfAsync(MediaItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        Content? parent = item.AttachedTo is { } parentId && _contents is not null ? await _contents.GetAsync(parentId, cancellationToken) : null;
        return await BuildAttachmentViewAsync(item, parent, cancellationToken);
    }

    private async Task<AttachmentView> BuildAttachmentViewAsync(MediaItem item, Content? parent, CancellationToken cancellationToken)
    {
        var exposeParent = _contents is not null && await CanExposeParentAsync(parent, cancellationToken);
        return new AttachmentView
        {
            Id = item.Id,
            Url = item.Url,
            FileName = item.FileName,
            MimeType = item.MimeType,
            Size = item.Size,
            IsImage = item.IsImage,
            Alt = item.Alt,
            Caption = item.Caption,
            Width = item.Width ?? 0,
            Height = item.Height ?? 0,
            Sizes = item.Variants.Keys.ToDictionary(static k => k, k => _media.UrlFor(item, k), StringComparer.Ordinal),
            ParentId = exposeParent ? parent!.Id : (_contents is null ? item.AttachedTo : null),
            ParentUrl = exposeParent && parent is { IsPublished: true } ? _router.PermalinkFor(parent) : null,
            ParentTitle = exposeParent ? parent!.Title : null,
        };
    }

    private async ValueTask<bool> CanExposeParentAsync(Content? parent, CancellationToken cancellationToken)
    {
        if (parent is null || parent.Status == ContentStatus.Trashed)
        {
            return false;
        }

        if (parent.IsPublished && !parent.IsProtected)
        {
            return true;
        }

        if (parent.IsPublished && parent.IsProtected && _passwordGate is not null && !_passwordGate.IsLocked(parent))
        {
            return true;
        }

        if (_currentUser?.IsAuthenticated != true || _authorizer is null)
        {
            return false;
        }

        var operation = parent.Status == ContentStatus.Private ? ContentOperation.Read : ContentOperation.Edit;
        return await _authorizer.CanAsync(_currentUser.Principal, operation, parent, cancellationToken);
    }

    /// <summary>由解析后的特色图生成图片视图（外部链接的 <see cref="ImageView.Id"/> 为 0，无预设尺寸时回退原图）。</summary>
    /// <param name="image">解析后的特色图。</param>
    /// <returns>视图。</returns>
    public static ImageView ImageViewOf(FeaturedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new ImageView
        {
            Id = image.MediaId ?? 0,
            Url = image.Url,
            Alt = image.Alt,
            Caption = image.Media?.Caption,
            Width = image.Width ?? 0,
            Height = image.Height ?? 0,
            MimeType = image.Media?.MimeType ?? "",
            Sizes = image.Sizes is { Count: > 0 } sizes
                ? new Dictionary<string, string>(sizes, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal),
        };
    }

    /// <summary>图片视图。</summary>
    /// <param name="item">媒体。</param>
    /// <returns>视图。</returns>
    public ImageView ImageViewOf(MediaItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new ImageView
        {
            Id = item.Id,
            Url = item.Url,
            Alt = item.Alt,
            Caption = item.Caption,
            Width = item.Width ?? 0,
            Height = item.Height ?? 0,
            MimeType = item.MimeType,
            Sizes = item.Variants.Keys.ToDictionary(static k => k, k => _media.UrlFor(item, k), StringComparer.Ordinal),
        };
    }

    /// <summary>第 N 页评论的地址（同 WordPress 的 <c>cpage</c>）：第一页不带参数。</summary>
    private static string CommentPageUrl(string path, int page, bool defaultLastPage) =>
        CommentLinks.PageFor(path, page == 1 && !defaultLastPage ? 0 : page);

    /// <summary>回复链接保留原固定链接的查询串和当前评论页。</summary>
    private static string ReplyUrlFor(string path, int page, long commentId, bool defaultLastPage) =>
        CommentLinks.ReplyFor(path, commentId, page == 1 && !defaultLastPage ? 0 : page);
}
