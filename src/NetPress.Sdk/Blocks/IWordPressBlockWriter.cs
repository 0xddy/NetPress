namespace NetPress.Blocks;

/// <summary>把区块树写成与 WXR 正文相同的 WordPress 区块标记。</summary>
public interface IWordPressBlockWriter
{
    /// <summary>序列化作者区块及属性。</summary>
    /// <param name="tree">区块树。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>带区块注释的正文。</returns>
    Task<string> WriteAsync(BlockTree tree, CancellationToken cancellationToken = default);
}
