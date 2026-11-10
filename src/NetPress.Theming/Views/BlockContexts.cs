using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Theming.Liquid;

namespace NetPress.Theming.Views;

/// <summary>
/// 主题这边组装 <see cref="BlockRenderOptions"/>：顶层上下文带上当前内容（<c>contentId</c>、<c>contentType</c>、<c>contentRef</c>，
/// 声明了 <see cref="BlockDefinition.UsesContext"/> 的区块据此取数据），再把本次请求的 <see cref="PageContext"/> 挂在
/// <see cref="PageContext.AmbientKey"/> 上——Liquid 区块模板要它才能用 <c>{% asset %}</c> / <c>{% csrf %}</c>。
/// 那一项不是给模板看的：<c>context</c> 里会被过滤掉（<see cref="LiquidBlockTemplateRenderer"/>），
/// 而 <see cref="PageContext"/> 不在模板的放行类型里，取到也是 nil。
/// </summary>
internal static class BlockContexts
{
    /// <summary>组装一次渲染的选项。</summary>
    /// <param name="content">当前内容；没有（区域、样板）为 <see langword="null"/>。</param>
    /// <param name="page">本次请求的页面上下文；没有为 <see langword="null"/>。</param>
    /// <param name="preview">是否编辑器预览（不走缓存、不排队资源）。</param>
    /// <param name="model">已经读取的当前内容，避免正文边界投影重复查询。</param>
    /// <returns>选项。</returns>
    public static BlockRenderOptions For(ContentRef? content, PageContext? page, bool preview = false, Content? model = null)
    {
        var context = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (page?.Request is { IsFrontPage: true, Page: 1 })
            context["siteFrontPage"] = true;
        if (content is { } reference)
        {
            context["contentId"] = reference.Id;
            context["contentType"] = reference.Type;
            context["contentRef"] = reference;
            if (model?.Id == reference.Id)
                context[BlockContextKeys.Content] = model;
        }

        // 页面上下文走选项的正式槽位，不混进模板能看到的 context
        return new BlockRenderOptions { Context = context, Preview = preview, Page = page, UseTemplateExamples = page?.UseTemplateExamples == true };
    }
}
