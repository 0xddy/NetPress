using NetPress.Blocks;

namespace NetPress.Themes;

/// <summary>在区块模板中展开当前主题声明的共享区域。</summary>
public interface IThemeTemplateParts
{
    /// <summary>在当前渲染会话中读取并渲染区域。不存在的区域返回 <see langword="null"/>。</summary>
    /// <param name="name">区域名。</param>
    /// <param name="context">引用区块的渲染上下文。</param>
    /// <returns>带区域标记的 HTML。</returns>
    ValueTask<Html?> RenderAsync(string name, BlockRenderContext context);
}
