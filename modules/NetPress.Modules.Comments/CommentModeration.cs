using System.Text.RegularExpressions;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Modules.Comments;

/// <summary>
/// 「讨论」设置里的评论分类与嵌套规则（照 WordPress <c>wp_allow_comment</c> / <c>check_comment</c>）：
/// 一条新评论该落到哪个状态、一条回复够不够浅。请求作用域。
/// </summary>
/// <remarks>
/// 顺序与 WordPress 一致，命中即止：能审核评论的人、内容的作者在自己的内容下评论，照旧直接通过（wp_allow_comment / wp_check_comment_data）；否则
/// 「禁止使用的评论关键字」→ 回收站、「必须人工批准」→ 待审、「审核关键词」→ 待审、链接数到上限 → 待审、
/// 「先前须有评论通过」开着就看这个邮箱（或这个用户）有没有通过过的评论，有则通过、没有则待审；开关关着一律通过。
/// 匹配作者名、邮箱、网址、正文、IP、浏览器用户代理，不分大小写；禁词还匹配去掉 HTML 标签后的正文。
/// </remarks>
public sealed partial class CommentModeration
{
    /// <summary>往上走几层就不再走了（防数据异常成环）。</summary>
    private const int MaxWalk = 64;

    private readonly ICommentStore _comments;
    private readonly ICapabilityChecker _capabilities;
    private readonly ICurrentUser _currentUser;
    private readonly ISiteOptions? _options;

    /// <summary>创建规则。</summary>
    /// <param name="comments">评论存储（查「先前有没有通过过的评论」与回复的层数）。</param>
    /// <param name="capabilities">能力判定。</param>
    /// <param name="currentUser">当前身份。</param>
    /// <param name="options">站点选项；没有（命令行、任务）就按缺省设置。</param>
    public CommentModeration(ICommentStore comments, ICapabilityChecker capabilities, ICurrentUser currentUser, ISiteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(comments);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(currentUser);
        _comments = comments;
        _capabilities = capabilities;
        _currentUser = currentUser;
        _options = options;
    }

    /// <summary>「讨论」设置；没有站点选项时是缺省值。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    public async ValueTask<DiscussionSettings> SettingsAsync(CancellationToken cancellationToken = default) =>
        _options is null ? new DiscussionSettings() : await _options.DiscussionAsync(cancellationToken);

    /// <summary>
    /// 一条新评论该落到哪个状态。草稿里的名字、邮箱、网址、正文应当已经规范化（<c>Comment.Normalize</c> 时就是这样）。
    /// </summary>
    /// <param name="draft">草稿。</param>
    /// <param name="content">所属内容（它的作者在自己的内容下评论直接通过，同 WordPress <c>user_id === post_author</c>）；不知道为 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns><see cref="CommentStatus"/> 之一。</returns>
    public async Task<string> StatusForAsync(CommentDraft draft, Content? content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if ((draft.UserId is { } userId && content?.AuthorId == userId)
            || await _capabilities.HasAsync(_currentUser.Principal, Capabilities.CommentsModerate, cancellationToken))
        {
            return CommentStatus.Approved;
        }

        var discussion = await SettingsAsync(cancellationToken);
        if (Hits(discussion.Blocklist, draft))
        {
            return CommentStatus.Trashed;       // WordPress 的「禁止使用的评论关键字」：直接进回收站
        }

        if (discussion.ModerateAll || Hits(discussion.ModerationKeys, draft) || TooManyLinks(draft.Body, discussion.MaxLinks))
        {
            return CommentStatus.Pending;
        }

        if (!discussion.ApproveKnown)
        {
            return CommentStatus.Approved;
        }

        return await KnownAsync(draft, cancellationToken) ? CommentStatus.Approved : CommentStatus.Pending;
    }

    /// <summary>这条草稿发出去会在第几层（顶层为 1）。</summary>
    /// <param name="parentId">回复的评论；顶层为 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>层数。</returns>
    public async Task<int> DepthOfAsync(long? parentId, CancellationToken cancellationToken = default)
    {
        var depth = 1;
        var id = parentId;
        while (id is { } current && depth <= MaxWalk)
        {
            depth++;
            id = (await _comments.GetAsync(current, cancellationToken))?.ParentId;
        }

        return depth;
    }

    /// <summary>
    /// 关键词命中：作者名、邮箱、网址、正文、去掉 HTML 标签的正文（<c>广&lt;b&gt;&lt;/b&gt;告</c> 前台显示出来就是「广告」）、IP、浏览器用户代理里
    /// 出现任意一个关键词（不分大小写的子串，同 WordPress 用 <c>wp_strip_all_tags</c> 后再比一次）。
    /// </summary>
    /// <param name="keys">关键词，一行一个。</param>
    /// <param name="draft">草稿。</param>
    /// <returns>命中为 <see langword="true"/>。</returns>
    public static bool Hits(IReadOnlyList<string> keys, CommentDraft draft) => Hits(keys, draft, stripTags: true);

    private static bool Hits(IReadOnlyList<string> keys, CommentDraft draft, bool stripTags)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(draft);
        if (keys.Count == 0)
        {
            return false;
        }

        string?[] fields = [draft.AuthorName, draft.AuthorEmail, draft.AuthorUrl, draft.Body, stripTags ? StripTags(draft.Body) : null, draft.IpAddress, draft.UserAgent];
        foreach (var key in keys)
        {
            var needle = key.Trim();
            if (needle.Length == 0)
            {
                continue;
            }

            foreach (var field in fields)
            {
                if (field is { Length: > 0 } value && value.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>统计正文链接，包含可自动识别的裸地址；带链接的文字和地址只算一次。</summary>
    /// <param name="body">正文。</param>
    /// <returns>链接数。</returns>
    public static int CountLinks(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return 0;
        }

        var count = 0;
        var span = body.AsSpan();
        var i = 0;
        while (i < span.Length)
        {
            if (span[i] == '<')
            {
                var gt = span[(i + 1)..].IndexOf('>');
                if (gt < 0)
                {
                    i++;
                    continue;
                }

                var tag = span.Slice(i, gt + 2);
                if (tag.Length >= 4 && (tag[1] == 'a' || tag[1] == 'A') && char.IsWhiteSpace(tag[2]))
                {
                    if (AnchorLink().IsMatch(tag))
                    {
                        count++;
                    }

                    var closeOffset = FindClosingAnchorEnd(span[(i + gt + 2)..]);
                    i = closeOffset >= 0 ? i + gt + 2 + closeOffset : i + gt + 2;
                    continue;
                }

                i += gt + 2;
                continue;
            }

            if ((i == 0 || (!IsWordChar(span[i - 1]) && span[i - 1] != ':'))
                && TryBareLinkLength(span[i..], out var length))
            {
                count++;
                i += length;
                continue;
            }

            i++;
        }

        return count;
    }

    private static int FindClosingAnchorEnd(ReadOnlySpan<char> rest)
    {
        var search = rest;
        var offset = 0;
        while (true)
        {
            var idx = search.IndexOf("</a", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return -1;
            }

            var pos = idx + 3;
            while (pos < search.Length && char.IsWhiteSpace(search[pos]))
            {
                pos++;
            }

            if (pos < search.Length && search[pos] == '>')
            {
                return offset + pos + 1;
            }

            offset += idx + 3;
            search = rest[offset..];
        }
    }

    private static bool TryBareLinkLength(ReadOnlySpan<char> slice, out int length)
    {
        var prefix = 0;
        if (slice.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            prefix = 8;
        }
        else if (slice.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            prefix = 7;
        }
        else if (slice.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase))
        {
            prefix = 6;
        }
        else if (slice.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            prefix = 4;
        }

        if (prefix == 0)
        {
            length = 0;
            return false;
        }

        var end = prefix;
        while (end < slice.Length && !char.IsWhiteSpace(slice[end]) && slice[end] is not ('<' or '>' or '"' or '\''))
        {
            end++;
        }

        length = end;
        return end > prefix;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>去掉 HTML 标签（同 wp_strip_all_tags：先整段去掉 script / style，再去掉其余标签）；SDK 里没有这个工具，模块自己写。</summary>
    private static string? StripTags(string? body)
    {
        if (string.IsNullOrEmpty(body) || !body.Contains('<', StringComparison.Ordinal))
        {
            return null;    // 没有标签：和原文一样，不必再比一次
        }

        return TagPattern().Replace(ScriptPattern().Replace(body, ""), "");
    }

    [GeneratedRegex(@"<(script|style)[^>]*?>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex ScriptPattern();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"^<a\b[^>]*\shref\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex AnchorLink();

    /// <summary>链接数到了上限（WordPress：「含这么多个以上链接」，即 ≥）；上限为 0 表示不限。</summary>
    private static bool TooManyLinks(string? body, int maxLinks) => maxLinks > 0 && CountLinks(body) >= maxLinks;

    /// <summary>这个邮箱（或这个用户）先前有通过过的评论。</summary>
    private async Task<bool> KnownAsync(CommentDraft draft, CancellationToken cancellationToken)
    {
        if (draft.UserId is { } userId
            && (await _comments.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Approved], UserId = userId, PageSize = 1 }, cancellationToken)).Total > 0)
        {
            return true;
        }

        return draft.AuthorEmail is { Length: > 0 } email
            && (await _comments.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Approved], AuthorEmail = email, PageSize = 1 }, cancellationToken)).Total > 0;
    }
}
