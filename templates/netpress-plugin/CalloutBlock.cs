using NetPress;
using NetPress.Blocks;

namespace Acme.Sample;

/// <summary>提示框的属性：按 camelCase 从区块属性 JSON 反序列化，名字与定义里的属性 schema 对应。</summary>
/// <param name="Text">提示文字（纯文本，输出时编码）。</param>
/// <param name="Tone">样式：<c>info</c> / <c>success</c> / <c>warning</c>。</param>
public sealed record CalloutAttrs(string? Text, string? Tone);

/// <summary>
/// <c>acme.sample/callout</c> 的渲染器：输出 <c>&lt;div class="acme-callout acme-callout--{样式}"&gt;文字&lt;/div&gt;</c>。
/// 渲染器在请求作用域里解析，所以可以用构造函数注入作用域服务（内容存储、媒体库……），这个例子不需要。
/// </summary>
public sealed class CalloutBlock : BlockRenderer<CalloutAttrs>
{
    /// <summary>认得的样式；存储里是别的值（旧版本、手改的 JSON）就当 <c>info</c>。</summary>
    private static readonly string[] Tones = ["info", "success", "warning"];

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<CalloutAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // 没写文字就什么都不输出：前台不留空框
        var text = context.TypedAttrs?.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return ValueTask.FromResult(Html.Empty);
        }

        var tone = context.TypedAttrs?.Tone is { } value && Array.IndexOf(Tones, value) >= 0 ? value : "info";

        // Wrapper 把 supports 算出来的 class（alignwide / alignfull、用户填的自定义类）接在自己的 class 后面；
        // 文字是用户输入，一律 Html.Escape。
        var wrapper = context.Wrapper("acme-callout acme-callout--" + tone);
        return ValueTask.FromResult(new Html($"<div{wrapper}>{Html.Escape(text)}</div>\n"));
    }
}
