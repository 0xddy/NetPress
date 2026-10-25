using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Routing;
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
    public ContentViewFactory(IHooks hooks, IBlockRenderer blocks, IPermalinkRouter router, IContentTypeRegistry types, ITermStore terms, IUserDirectory users, IMediaLibrary media, ICommentStore comments, IContentPasswordGate? passwordGate = null)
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
    }

    /// <summary>一批内容的视图（顺序不变），关联已填好。</summary>
    /// <param name="items">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>视图。</returns>
    public async Task<List<ContentView>> CreateAsync(IReadOnlyList<Content> items, CancellationToken cancellationToken = default)
    {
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
        var mediaIds = items.Where(static c => c.FeaturedMediaId is not null).Select(static c => c.FeaturedMediaId!.Value).Distinct().ToList();
        var media = mediaIds.Count == 0 ? new Dictionary<long, MediaItem>() : await _media.ForIdsAsync(mediaIds, cancellationToken);
        var counts = await _comments.CountsAsync(ids, cancellationToken);

        for (var i = 0; i < views.Count; i++)
        {
            var content = items[i];
            var view = views[i];
            if (byContent.TryGetValue(content.Id, out var byTaxonomy))
            {
                foreach (var (taxonomy, terms) in byTaxonomy)
                {
                    view.Terms[taxonomy] = [.. terms.Select(TermViewOf)];
                }
            }

            if (content.AuthorId is { } authorId && authors.TryGetValue(authorId, out var author))
            {
                view.Author = AuthorViewOf(author);
            }

            if (content.FeaturedMediaId is { } mediaId && media.TryGetValue(mediaId, out var item))
            {
                view.FeaturedImage = ImageViewOf(item);
            }

            view.CommentCount = counts.GetValueOrDefault(content.Id);
            view.CommentsOpen = _types.Find(content.Type)?.Supports.HasFlag(ContentFeature.Comments) == true;
        }

        return views;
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
}
