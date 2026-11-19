namespace NetPress.Comments;

/// <summary>匿名提交者查看本人待审评论的短期凭据；与表单记住资料及用户认证分离。</summary>
public interface ICommentPendingAccess
{
    /// <summary>仅在待审评论成功写入后签发，绑定站点、评论与文章，有效期十分钟。</summary>
    /// <param name="comment">本次成功提交的待审评论。</param>
    /// <returns>可放入 moderation-hash 查询参数的受保护凭据。</returns>
    string Issue(Comment comment);

    /// <summary>校验当前请求的评论 ID 与凭据；过期、篡改或缺少参数均返回空。同一次成功提交可读取刚签发的引用以生成重定向。</summary>
    /// <returns>仅允许读取这一条待审评论的引用；不按邮箱扩大范围。</returns>
    CommentRef? Read();

    /// <summary>仅向凭据所属文章的链接保留当前有效凭据，不传播到其他文章。</summary>
    /// <param name="permalink">文章的原有固定链接。</param>
    /// <param name="contentId">文章 ID。</param>
    /// <returns>保留原查询参数且按所属文章限制凭据的新链接。</returns>
    string Preserve(string permalink, long contentId);
}
