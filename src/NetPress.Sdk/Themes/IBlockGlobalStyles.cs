namespace NetPress.Themes;

/// <summary>活动主题中各区块的有效值和移除用户覆盖后继承的值。整个设置行共享同一版本。</summary>
public sealed class BlockGlobalStyleState
{
    /// <summary>活动主题 ID。</summary>
    public string Theme { get; set; } = "";

    /// <summary>读取时的设置版本；尚无设置时为 -1。</summary>
    public int Version { get; set; }

    /// <summary>按区块类型索引的有效值。</summary>
    public Dictionary<string, Dictionary<string, string>> Values { get; set; } = [];

    /// <summary>按区块类型索引的主题默认值。</summary>
    public Dictionary<string, Dictionary<string, string>> Inherited { get; set; } = [];
}

/// <summary>当前主题的区块选择器。一次渲染始终使用同一份快照，空主题输出普通 HTML。</summary>
public interface IBlockStyleScopes
{
    /// <summary>返回区块类型与根元素类名的只读快照。</summary>
    IReadOnlyDictionary<string, string> Classes { get; }
}

/// <summary>读取和原子更新当前主题的区块默认样式。</summary>
public interface IBlockGlobalStyles
{
    /// <summary>读取所有支持的区块，供同一篇文章连续应用不同类型的样式。</summary>
    Task<BlockGlobalStyleState> GetAsync(CancellationToken cancellationToken);

    /// <summary>只更新所选类型与属性；主题或版本冲突时返回空引用。</summary>
    Task<BlockGlobalStyleState?> ApplyAsync(string theme, int version, IReadOnlyDictionary<string, Dictionary<string, string>> changes, CancellationToken cancellationToken);
}

/// <summary>在主题设置草稿中合并区块默认样式，不写入存储。</summary>
public interface IBlockGlobalStyleDrafts
{
    /// <summary>每种受支持区块可编辑的样式属性。</summary>
    IReadOnlyDictionary<string, IReadOnlyList<string>> Properties { get; }

    /// <summary>合并已校验的修改，空字符串移除覆盖。无效修改返回空引用。</summary>
    ThemeSettings? Apply(ThemeSettings settings, IReadOnlyDictionary<string, Dictionary<string, string>> changes);
}
