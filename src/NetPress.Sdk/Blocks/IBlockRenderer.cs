namespace NetPress.Blocks;

/// <summary>把区块树渲染成 HTML。阶段 2 是核心区块的最小渲染器；区块注册表、属性过滤、接管与缓存随阶段 7 加入。</summary>
public interface IBlockRenderer
{
    /// <summary>能渲染的区块类型名（<c>core/paragraph</c>……）。</summary>
    IReadOnlyList<string> SupportedTypes { get; }

    /// <summary>渲染。未知类型的区块前台不输出。</summary>
    /// <param name="tree">区块树。</param>
    /// <returns>HTML。</returns>
    Html Render(BlockTree tree);
}
