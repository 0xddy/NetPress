using NetPress.Blocks;
using NetPress.Contents;

namespace NetPress.Comments;

/// <summary>主题提供的评论表单，复用站点注册表单、防伪与评论提交管线。</summary>
public interface ICommentFormRenderer
{
    /// <summary>呈现当前访客可用的表单；无请求、评论关闭或内容受密码保护时为空。</summary>
    /// <param name="content">当前内容快照。</param>
    /// <param name="wrapper">经区块能力校验的外观。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表单 HTML；令牌及访客状态不能存入正文或共享缓存。</returns>
    ValueTask<Html> RenderAsync(Content content, BlockWrapperAttributes wrapper, CancellationToken cancellationToken = default);
}
