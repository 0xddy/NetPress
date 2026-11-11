using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Blocks;

/// <summary>独立文章链接，从当前循环项或文章上下文取地址，不依赖摘要是否为空。</summary>
public sealed class ReadMoreBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await PostData.CurrentAsync(context).ConfigureAwait(false) is not { } content || PostData.Permalink(context, content) is not { } url)
            return Html.Empty;
        var translator = PostData.Translator(context.Services);
        var label = context.Block.GetString("content");
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        if (context.Options.Preview && context.Context.ContainsKey(BlockContextKeys.Query))
        {
            var markup = string.IsNullOrEmpty(label) ? "<br>" : QuoteBlock.SanitizeCitation(label, sanitizer);
            return new Html("<a" + context.Wrapper("np-block-read-more") + ">" + markup + "</a>\n");
        }
        if (label is null or "" or "0")
            label = translator["ContentBoundary.ReadMore"].Value;
        var title = context.Services.GetService<IHooks>()?.Apply(ContentHooks.Title.For(content.Type), content.Title, content.Ref) ?? content.Title;
        if (title.Length == 0)
            title = translator["ReadMore.UntitledPost", content.Id.ToString(CultureInfo.InvariantCulture)].Value;
        var target = context.Block.GetString("linkTarget") ?? "_self";
        return new Html("<a" + context.Wrapper("np-block-read-more") + " href=\"" + Html.Escape(url) + "\" target=\"" + Html.Escape(target) + "\">" +
            QuoteBlock.SanitizeCitation(label, sanitizer) + "<span class=\"screen-reader-text\">" + Html.Escape(translator["ReadMore.ScreenReaderSuffix", title].Value) + "</span></a>\n");
    }
}
