namespace NetPress.Blocks;

/// <summary>一个区块样式（相当于 <c>register_block_style</c>）：编辑器里可选的变体，渲染成 <c>is-style-{name}</c> 类。</summary>
/// <param name="Block">区块名，如 <c>core/button</c>。</param>
/// <param name="Name">样式名，如 <c>outline</c>。</param>
/// <param name="Label">显示名。</param>
/// <param name="PluginId">登记者（插件或主题 ID）。</param>
public sealed record BlockStyleDefinition(string Block, string Name, string Label, string PluginId);

/// <summary>区块样式注册表：插件与主题登记，编辑器读取；子主题可以按区块与名字移除父主题登记的。冻结后只读。</summary>
public interface IBlockStyleRegistry : IRegistry
{
    /// <summary>全部样式，按登记顺序。</summary>
    IReadOnlyList<BlockStyleDefinition> All { get; }

    /// <summary>某个区块的样式。</summary>
    /// <param name="block">区块名。</param>
    /// <returns>样式列表。</returns>
    IReadOnlyList<BlockStyleDefinition> For(string block);

    /// <summary>登记一个样式；同一区块下重名抛异常。</summary>
    /// <param name="block">区块名：<c>命名空间/名字</c>。</param>
    /// <param name="name">样式名：小写字母开头，只能含小写字母、数字、连字符。</param>
    /// <param name="label">显示名。</param>
    void AddStyle(string block, string name, string label);

    /// <summary>移除一个样式（谁登记的都行）。</summary>
    /// <param name="block">区块名。</param>
    /// <param name="name">样式名。</param>
    /// <returns>是否存在并移除。</returns>
    bool RemoveStyle(string block, string name);
}
