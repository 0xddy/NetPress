namespace NetPress.Modules.Posts;

/// <summary>文章与页面。阶段 2 第 3 周注册 post、page 内容类型与正文过滤器。</summary>
public sealed class PostsPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
