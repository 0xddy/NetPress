using NetPress.Users;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    /// <summary>同子系统评论查询复用内容表达式权限，不物化全站目录或额外读取正文。</summary>
    internal IQueryable<long> CommentContentIds(IReadOnlyList<string> types, IReadOnlyList<string> statuses) =>
        BuildRows(new ContentQuery { Types = types, Statuses = statuses }, _currentUser?.Principal ?? NetPressClaims.SystemPrincipal, [], applyStatuses: true)
            .Select(value => value.Id);
}
