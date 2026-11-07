using Microsoft.Extensions.DependencyInjection;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>按名称引用主题区域，区域内容与模板结构分别保存。</summary>
internal sealed class TemplatePartBlock : BlockRenderer
{
    internal const string Name = "core/template-part";

    public TemplatePartBlock()
    {
    }

    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Block.GetString("slug") is not { Length: > 0 } name ||
            context.Services.GetService<IThemeTemplateParts>() is not { } parts ||
            await parts.RenderAsync(name, context).ConfigureAwait(false) is not { } html)
        {
            return Html.Empty;
        }

        var tagName = context.Block.GetString("tagName");
        var tag = tagName is "header" or "footer" or "aside" or "section" or "nav" ? tagName : "div";
        return new Html($"<{tag}{context.Wrapper("np-template-part")}>{html.Value}</{tag}>\n");
    }
}
