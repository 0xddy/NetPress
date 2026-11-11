using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>原生摘要只从文章当前页的可见正文文字生成，避免执行动态区块。</summary>
internal static class PostExcerptSource
{
    internal static string For(BlockRenderContext context, Content content)
    {
        var request = context.Services.GetService<IRequestContext>();
        var singular = !context.Options.Preview && request is { IsSingular: true } && request.Content?.Id == content.Id;
        var page = singular ? request?.Page ?? 1 : 1;
        var selected = BlockContentPagination.GetPage(content.Body, page);
        var blocks = selected.Blocks.AsEnumerable();
        if (!singular)
            blocks = blocks.TakeWhile(static block => block.Type != "core/more");
        else if (page <= 1 && selected.Blocks.Any(static block => block.Type == "core/more" && block.GetBoolean("noTeaser")))
            blocks = blocks.SkipWhile(static block => block.Type != "core/more");

        selected.Blocks = [.. VisibleTextBlocks(blocks)];
        var registry = context.Services.GetService<IBlockRegistry>() ?? CoreBlocks.Default;
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        return PlainText(AuthoredBodyMarkup.For(selected, registry, sanitizer));
    }

    internal static string PlainText(string markup)
    {
        using var document = new HtmlParser().ParseDocument(markup);
        foreach (var element in document.QuerySelectorAll("script, style, sup[data-fn]"))
            element.Remove();
        return document.Body?.TextContent ?? "";
    }

    private static IEnumerable<Block> VisibleTextBlocks(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (BlockVisibilitySupport.IsOmitted(block) || block.Type is not
                ("core/columns" or "core/column" or "core/group" or "core/freeform" or "core/heading" or "core/html" or
                 "core/list" or "core/list-item" or "core/media-text" or "core/paragraph" or "core/preformatted" or
                 "core/pullquote" or "core/quote" or "core/table" or "core/verse"))
            {
                continue;
            }
            yield return block.Children.Count == 0 ? block : new Block
            {
                Type = block.Type,
                Attrs = block.Attrs,
                Children = [.. VisibleTextBlocks(block.Children)],
            };
        }
    }
}
