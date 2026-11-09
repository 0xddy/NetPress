using NetPress.Blocks;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>把当前主题的样板交给 <see cref="IBlockPatterns"/>（Shell 单例；主题文件变了随运行时一起失效）。</summary>
/// <param name="runtime">主题运行时。</param>
internal sealed class ThemePatternSource(ThemeRuntime runtime) : IBlockPatternSource
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<BlockPattern>> GetPatternsAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(runtime.InserterPatterns());

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<BlockPatternCategory>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var categories = runtime.Chain
            .Where(static theme => theme.Manifest.PatternCategories is not null)
            .SelectMany(static theme => theme.Manifest.PatternCategories!)
            .Where(static category => !string.IsNullOrWhiteSpace(category.Key) && !string.IsNullOrWhiteSpace(category.Value))
            .DistinctBy(static category => category.Key, StringComparer.Ordinal)
            .Select(category => new BlockPatternCategory(category.Key, runtime.Translate(category.Value)))
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<BlockPatternCategory>>(categories);
    }
}
