namespace NetPress.Modules.Comments;

/// <summary>评论。阶段 3 实现。</summary>
public sealed class CommentsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
