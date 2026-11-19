namespace NetPress.Comments;

/// <summary>
/// 文章编辑者的私有批注存储。与访客评论共享条目形状和全局 ID，但不进入评论查询、计数或公开端点。
/// 调用方必须先验证所属内容的编辑权限；不受文章是否发布及是否开放评论影响。
/// <see cref="CommentStatus.Pending"/> 表示未解决，<see cref="CommentStatus.Approved"/> 表示已解决。
/// 状态变更记录以根批注的回复保存，<c>Fields["_wp_note_status"]</c> 为 <c>resolved</c> 或 <c>reopen</c>。
/// </summary>
public interface IEditorNoteStore
{
    /// <summary>按创建时间与 ID 分页读取某篇内容的全部批注、回复及状态记录。</summary>
    /// <param name="contentId">所属内容。</param>
    /// <param name="page">从一开始的页码。</param>
    /// <param name="pageSize">每页数量，范围 1–500。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>批注页，不包含普通评论。</returns>
    ValueTask<CommentPage> QueryAsync(long contentId, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default);

    /// <summary>统计各内容的根批注。调用方须先按所属内容筛选可编辑 ID。</summary>
    async ValueTask<IReadOnlyDictionary<long, int>> CountThreadsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default)
    {
        var counts = new Dictionary<long, int>();
        foreach (var id in contentIds.Distinct())
        {
            var page = await QueryAsync(id, pageSize: CommentQuery.MaxPageSize, cancellationToken: cancellationToken);
            var count = page.Items.Count(static note => note.ParentId is null);
            for (var index = 2; index <= page.TotalPages; index++)
            {
                var next = await QueryAsync(id, index, CommentQuery.MaxPageSize, cancellationToken);
                count += next.Items.Count(static note => note.ParentId is null);
            }
            counts[id] = count;
        }
        return counts;
    }

    /// <summary>读取一条批注；ID 必须同时属于指定内容。</summary>
    /// <param name="contentId">所属内容。</param>
    /// <param name="id">批注 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>批注；没有时为空。</returns>
    ValueTask<Comment?> GetAsync(long contentId, long id, CancellationToken cancellationToken = default);

    /// <summary>新建、回复或编辑批注；修改须提供版本。根批注解决或重开时原子追加状态记录。导入不自动追加。</summary>
    /// <param name="draft">批注草稿；只支持未解决/已解决状态，回复必须指向同篇根批注。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存后的批注。</returns>
    ValueTask<Comment> SaveAsync(CommentDraft draft, CancellationToken cancellationToken = default);

    /// <summary>按版本永久删除；根批注连同所有回复与状态记录删除，不触及普通评论。</summary>
    /// <param name="contentId">所属内容。</param>
    /// <param name="id">批注 ID。</param>
    /// <param name="version">读取时的版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>不存在时为假。</returns>
    ValueTask<bool> DeleteAsync(long contentId, long id, int version, CancellationToken cancellationToken = default);
}
