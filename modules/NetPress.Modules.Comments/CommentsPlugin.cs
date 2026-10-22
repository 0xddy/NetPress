namespace NetPress.Modules.Comments;

/// <summary>
/// 评论模块：评论的存储、审核能力（<c>comments:moderate</c>）与钩子在核心内容子系统里（表由核心迁移管理，见 17）；本模块是启停开关与扩展点的落脚处——
/// 评论表单与端点随 REST API 加入，反垃圾、通知等在这里挂 <c>Comment.InitialStatus</c> / <c>Comment.Saving</c>。
/// </summary>
public sealed class CommentsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
