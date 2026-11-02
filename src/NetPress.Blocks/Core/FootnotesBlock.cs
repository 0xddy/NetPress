using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>文章脚注列表的已保存注释。</summary>
/// <param name="Notes">按引用顺序排列的注释。</param>
public sealed record FootnotesAttrs(JsonElement? Notes);

/// <summary>输出带独立锚点的脚注列表；空列表在访客页没有占位。</summary>
public sealed class FootnotesBlock : BlockRenderer<FootnotesAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<FootnotesAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TypedAttrs?.Notes is not { } raw)
            return ValueTask.FromResult(Html.Empty);
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        var notes = BlockFootnotes.Notes(raw, sanitizer.SanitizeBlockInline);
        if (notes.Count == 0)
            return ValueTask.FromResult(Html.Empty);
        var translator = context.Services.GetService<IStringLocalizer>() ?? I18n.Source;
        var html = new StringBuilder("<ol").Append(context.Wrapper("np-block-footnotes")).Append('>');
        for (var i = 0; i < notes.Count; i++)
        {
            var note = notes[i]!;
            var id = note["id"]!.GetValue<string>();
            html.Append("<li id=\"").Append(id).Append("\">").Append(note["content"]!.GetValue<string>())
                .Append(" <a href=\"#").Append(id).Append("-link\" aria-label=\"")
                .Append(Html.Escape(translator["Footnotes.Backlink", i + 1].Value)).Append("\">↩︎</a></li>");
        }
        return ValueTask.FromResult(new Html(html.Append("</ol>\n").ToString()));
    }
}
