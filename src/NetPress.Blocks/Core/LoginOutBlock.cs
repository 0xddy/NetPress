using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>只读登录状态示意；访客输出由主题账号表单契约提供。</summary>
public sealed class LoginOutBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Options.Preview)
            return ValueTask.FromResult(new Html("<div" + context.Wrapper("np-block-loginout logged-in") + "><a href=\"#login-pseudo-link\">" + Html.Escape(PostData.Translator(context.Services)["PostCommentsForm.LogOut"].Value) + "</a></div>\n"));
        var wrapper = context.WrapperAttributes;
        if (context.Block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty("elements", out var elements))
        {
            var color = BlockElements.TextColor(elements, "link");
            string? hover = null;
            if (elements.ValueKind == JsonValueKind.Object && elements.TryGetProperty("link", out var link) && link.ValueKind == JsonValueKind.Object && link.TryGetProperty(":hover", out var hoverValue))
                hover = BlockElements.TextColor(JsonSerializer.SerializeToElement(new { link = hoverValue }), "link");
            wrapper = wrapper with { Style = (wrapper.Style ?? "") + (color is null ? "" : ";--np-loginout-link-color:" + color) + (hover is null ? "" : ";--np-loginout-link-hover:" + hover) };
        }
        return context.Services.GetService<ILoginOutRenderer>()?.RenderAsync(context.Block.GetBoolean("displayLoginAsForm"), context.Block.GetBoolean("redirectToCurrent", true), wrapper, context.CancellationToken)
            ?? ValueTask.FromResult(Html.Empty);
    }
}
