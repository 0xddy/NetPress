using NetPress.Blocks;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>把当前主题的样板交给 <see cref="IBlockPatterns"/>（Shell 单例；主题文件变了随运行时一起失效）。</summary>
/// <param name="runtime">主题运行时。</param>
internal sealed class ThemePatternSource(ThemeRuntime runtime) : IBlockPatternSource
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<BlockPattern>> GetPatternsAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(runtime.InserterPatterns());
}
