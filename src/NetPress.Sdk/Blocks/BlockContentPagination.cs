namespace NetPress.Blocks;

/// <summary>文章正文的顶层分页边界；忽略开头一个分页符，连续边界保留空页，不改变持久化树。</summary>
public static class BlockContentPagination
{
    /// <summary>正文的页数。没有分页符也有一页。</summary>
    /// <param name="tree">完整正文。</param>
    /// <returns>页数。</returns>
    public static int CountPages(BlockTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return 1 + tree.Blocks.Skip(tree.Blocks.Count > 0 && tree.Blocks[0].Type == "core/nextpage" ? 1 : 0)
            .Count(static block => block.Type == "core/nextpage");
    }

    /// <summary>选取正文一页，页码限制在有效范围内；保留区块身份和正文钩子排除项。</summary>
    /// <param name="tree">完整正文。</param>
    /// <param name="page">从一开始的页码。</param>
    /// <returns>该页正文。</returns>
    public static BlockTree GetPage(BlockTree tree, int page)
    {
        ArgumentNullException.ThrowIfNull(tree);
        page = Math.Clamp(page, 1, CountPages(tree));
        var current = 1;
        var blocks = new List<Block>();
        var start = tree.Blocks.Count > 0 && tree.Blocks[0].Type == "core/nextpage" ? 1 : 0;
        foreach (var block in tree.Blocks.Skip(start))
        {
            if (block.Type == "core/nextpage")
                current++;
            else if (current == page)
                blocks.Add(block);
        }
        return new BlockTree { Version = tree.Version, Blocks = blocks, IgnoredHookedBlocks = tree.IgnoredHookedBlocks };
    }
}
