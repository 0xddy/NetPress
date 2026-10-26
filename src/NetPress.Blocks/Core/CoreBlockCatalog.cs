namespace NetPress.Blocks;

/// <summary>核心区块的定义（不起 Shell 也拿得到）：开发者参考与没有 Shell 容器的工具用。站点里的全部区块（含插件的）请用 <see cref="IBlockRegistry"/>。</summary>
public static class CoreBlockCatalog
{
    /// <summary>核心区块，按登记顺序（也是插入器里的顺序）。</summary>
    public static IReadOnlyList<BlockDefinition> All => CoreBlocks.Default.All;
}
