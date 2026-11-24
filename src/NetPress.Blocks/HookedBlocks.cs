using NetPress.Hooks;

namespace NetPress.Blocks;

/// <summary>
/// 区块钩子的索引：锚点区块名 → 位置 → 钩在上面的区块名（按登记顺序）。由登记表里各定义的 <see cref="BlockDefinition.BlockHooks"/> 建。
/// </summary>
internal sealed class HookIndex
{
    private static readonly IReadOnlyList<string> None = [];

    private readonly Dictionary<(string Anchor, BlockHookPosition Position), List<string>> _map = [];

    private HookIndex()
    {
    }

    /// <summary>没有任何定义声明钩子。</summary>
    public bool IsEmpty => _map.Count == 0;

    /// <summary>按定义建索引。</summary>
    /// <param name="definitions">全部定义。</param>
    /// <returns>索引。</returns>
    public static HookIndex Build(IReadOnlyList<BlockDefinition> definitions)
    {
        var index = new HookIndex();
        foreach (var definition in definitions)
        {
            foreach (var (anchor, position) in definition.BlockHooks)
            {
                if (anchor == definition.Name)
                {
                    continue;
                }

                if (!index._map.TryGetValue((anchor, position), out var names))
                {
                    names = [];
                    index._map[(anchor, position)] = names;
                }

                names.Add(definition.Name);
            }
        }

        return index;
    }

    /// <summary>钩在某个锚点某个位置上的区块名。</summary>
    /// <param name="anchor">锚点区块名。</param>
    /// <param name="position">位置。</param>
    /// <returns>区块名；没有为空表。</returns>
    public IReadOnlyList<string> For(string anchor, BlockHookPosition position) =>
        _map.TryGetValue((anchor, position), out var names) ? names : None;
}

/// <summary>
/// 渲染前把钩子区块插进区块树（相当于 WordPress 的 <c>apply_block_hooks_to_content</c>）：每个锚点区块的前 / 后，能放子区块的锚点里的头 / 尾；
/// 树的根是 <see cref="BlockRenderOptions.HookAnchor"/>（正文）时插到树的开头或末尾。每处先过 <see cref="BlockHooks.Hooked"/>，
/// 再去掉锚点忽略表里的、没有定义的、与锚点同类型的。插进来的区块不再当锚点。没东西可插时原样返回同一棵树。
/// </summary>
internal static class HookedBlocks
{
    /// <summary>展开一棵树。</summary>
    /// <param name="tree">区块树。</param>
    /// <param name="index">钩子索引。</param>
    /// <param name="registry">定义登记表。</param>
    /// <param name="hooks">钩子（插件的 <see cref="BlockHooks.Hooked"/> 处理器）；没有为 <see langword="null"/>。</param>
    /// <param name="options">这次渲染的选项。</param>
    /// <returns>插好钩子区块的树。</returns>
    public static BlockTree Expand(BlockTree tree, HookIndex index, IBlockRegistry registry, IHooks? hooks, BlockRenderOptions options)
    {
        var filtered = hooks is not null && hooks.HasHandlers(BlockHooks.Hooked);
        if (index.IsEmpty && !filtered)
        {
            return tree;
        }

        var expander = new Expander(index, registry, filtered ? hooks : null, options);
        var blocks = expander.List(tree.Blocks);
        if (options.HookAnchor is { } anchor)
        {
            var ignored = tree.IgnoredHookedBlocks;
            var head = expander.Hooked(anchor, null, BlockHookPosition.Before, ignored).Concat(expander.Hooked(anchor, null, BlockHookPosition.FirstChild, ignored)).ToList();
            var tail = expander.Hooked(anchor, null, BlockHookPosition.LastChild, ignored).Concat(expander.Hooked(anchor, null, BlockHookPosition.After, ignored)).ToList();
            if (head.Count > 0 || tail.Count > 0)
            {
                blocks = [.. head, .. blocks, .. tail];
            }
        }

        return ReferenceEquals(blocks, tree.Blocks) ? tree : new BlockTree { Version = tree.Version, Blocks = blocks, IgnoredHookedBlocks = tree.IgnoredHookedBlocks };
    }

    /// <summary>展开一个区块（单块预览）：它的子区块照常展开，它自己前后不插（没有同级）。</summary>
    /// <param name="block">区块。</param>
    /// <param name="index">钩子索引。</param>
    /// <param name="registry">定义登记表。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="options">这次渲染的选项。</param>
    /// <returns>展开后的区块。</returns>
    public static Block ExpandBlock(Block block, HookIndex index, IBlockRegistry registry, IHooks? hooks, BlockRenderOptions options)
    {
        var filtered = hooks is not null && hooks.HasHandlers(BlockHooks.Hooked);
        return index.IsEmpty && !filtered ? block : new Expander(index, registry, filtered ? hooks : null, options).Children(block);
    }

    private sealed class Expander(HookIndex index, IBlockRegistry registry, IHooks? hooks, BlockRenderOptions options)
    {
        private const int MaxDepth = 64;

        /// <summary>展开一列同级区块；没变化返回同一个列表。</summary>
        public IReadOnlyList<Block> List(IReadOnlyList<Block> blocks, int depth = 0)
        {
            if (depth >= MaxDepth || blocks.Count == 0)
            {
                return blocks;
            }

            List<Block>? result = null;
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                var expanded = Children(block, depth);
                var before = Hooked(block.Type, block, BlockHookPosition.Before, block.IgnoredHookedBlocks);
                var after = Hooked(block.Type, block, BlockHookPosition.After, block.IgnoredHookedBlocks);
                if (result is null && (before.Count > 0 || after.Count > 0 || !ReferenceEquals(expanded, block)))
                {
                    result = new List<Block>(blocks.Count + before.Count + after.Count);
                    for (var j = 0; j < i; j++)
                    {
                        result.Add(blocks[j]);
                    }
                }

                if (result is null)
                {
                    continue;
                }

                result.AddRange(before);
                result.Add(expanded);
                result.AddRange(after);
            }

            return result is null ? blocks : result;
        }

        /// <summary>展开一个区块的子区块（能放子区块的锚点里插头尾）；没变化返回同一个区块。</summary>
        public Block Children(Block block, int depth = 0)
        {
            if (depth >= MaxDepth)
            {
                return block;
            }

            var children = List(block.Children, depth + 1);
            if (registry.Find(block.Type) is { Content.Kind: BlockContentKind.Blocks })
            {
                var first = Hooked(block.Type, block, BlockHookPosition.FirstChild, block.IgnoredHookedBlocks);
                var last = Hooked(block.Type, block, BlockHookPosition.LastChild, block.IgnoredHookedBlocks);
                if (first.Count > 0 || last.Count > 0)
                {
                    children = [.. first, .. children, .. last];
                }
            }

            return ReferenceEquals(children, block.Children)
                ? block
                : new Block { Id = block.Id, Name = block.Name, Visibility = block.Visibility, NeedsReview = block.NeedsReview, Type = block.Type, Attrs = block.Attrs, Version = block.Version, Children = children, Bindings = block.Bindings, IgnoredHookedBlocks = block.IgnoredHookedBlocks };
        }

        /// <summary>某个锚点某个位置上要插的区块（已过滤）。</summary>
        public List<Block> Hooked(string anchorType, Block? anchor, BlockHookPosition position, IReadOnlyList<string>? ignored)
        {
            // 正文区块在读取目标内容后，以正文树的虚拟锚点统一插入钩子，并尊重该正文保存的忽略表。
            // 模板中的占位区块不另插一次，否则已实体化或被作者删除的正文钩子会在模板外重复出现。
            if (anchor is not null && anchorType == BlockHookAnchors.PostContent)
                return [];
            IReadOnlyList<string> names = index.For(anchorType, position);
            if (hooks is not null)
            {
                names = hooks.Apply(BlockHooks.Hooked, names, new BlockHookedArgs(position, anchorType, anchor, options));
            }

            if (names.Count == 0)
            {
                return [];
            }

            var result = new List<Block>(names.Count);
            foreach (var name in names)
            {
                if (name == anchorType || ignored?.Contains(name, StringComparer.Ordinal) == true || registry.Find(name) is null)
                {
                    continue;
                }

                result.Add(new Block { Type = name });
            }

            return result;
        }
    }
}
