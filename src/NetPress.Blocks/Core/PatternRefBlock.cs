using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Contents;

namespace NetPress.Blocks;

/// <summary>同步样板引用的属性。</summary>
/// <param name="Ref">样板的内容 ID。</param>
/// <param name="Content">本次引用按块名与属性保存的覆盖。</param>
public sealed record PatternRefAttrs(long? Ref, JsonElement? Content = null);

/// <summary>
/// 同步样板的引用（<c>core/pattern-ref</c>，相当于 WordPress 的 <c>core/block</c>）：按 <c>ref</c> 读样板内容并应用本次引用的覆盖。
/// 只认已发布、没有密码的 <see cref="PatternContent.Type"/>；读不到时前台什么都不输出，编辑器预览里给一行占位。
/// 样板里再引用样板可以，引用回自己（直接或间接）的那一层不展开。
/// </summary>
public sealed class PatternRefBlock : BlockRenderer<PatternRefAttrs>
{
    /// <summary>上下文里记已展开的样板链的键（防自引用）。</summary>
    internal const string ChainKey = "netpress.patternChain";
    internal const string OverridesKey = "netpress.patternOverrides";

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<PatternRefAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var translator = PostData.Translator(context.Services);
        if (context.TypedAttrs?.Ref is not { } id || id <= 0)
        {
            return Placeholder(context, translator["PatternRefBlock.NoPatternSelected"].Value);
        }

        context.Inner.AddCacheTag("content:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var chain = context.Context.TryGetValue(ChainKey, out var value) && value is long[] seen ? seen : [];
        if (chain.Contains(id))
        {
            BlocksLog.PatternRecursion(context.Services.GetService<ILoggerFactory>()?.CreateLogger<PatternRefBlock>(), id);
            return Placeholder(context, translator["PatternRefBlock.ThePatternReferencesItself"].Value);
        }

        if (context.Services.GetService<IContentStore>() is not { } store
            || context.Services.GetService<IBlockRenderer>() is not { } renderer
            || await store.GetAsync(id, context.CancellationToken).ConfigureAwait(false) is not { Type: PatternContent.Type, Status: ContentStatus.Published, Password: null or "" } pattern)
        {
            return Placeholder(context, translator["PatternRefBlock.ThePatternHasBeenDeletedOrIsNotPublished"].Value);
        }

        var nested = new Dictionary<string, object?>(context.Context, StringComparer.Ordinal)
        {
            [ChainKey] = (long[])[.. chain, id],
            [OverridesKey] = context.TypedAttrs.Content,
        };
        var result = await renderer.RenderDocumentAsync(pattern.Body, context.Options with { Context = nested }, context.CancellationToken).ConfigureAwait(false);
        foreach (var tag in result.CacheTags)
            context.Inner.AddCacheTag(tag);
        return result.Html;
    }

    /// <summary>前台不输出；编辑器预览里给一行说明。</summary>
    private static Html Placeholder(BlockRenderContext context, string message)
        => context.Options.Preview ? new Html($"<div class=\"np-pattern-ref np-pattern-ref--missing\">{Html.Escape(message)}</div>\n") : Html.Empty;
}
