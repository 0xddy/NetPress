namespace NetPress.Blocks;

/// <summary>用 Liquid 模板渲染一个区块时交给模板引擎的东西。</summary>
/// <param name="Definition">定义（<see cref="BlockRender.Template"/> 是插件给的模板路径）。</param>
/// <param name="Context">渲染上下文：区块、属性、已渲染的子区块、父级上下文、supports 包装属性。</param>
public sealed record BlockTemplateRequest(BlockDefinition Definition, BlockRenderContext Context);

/// <summary>
/// 把区块的 Liquid 模板渲染成 HTML（主题子系统实现）：先找主题层叠里的 <c>blocks/{命名空间}/{名字}.liquid</c>，
/// 没有就用定义里的模板文件。模板里可用 <c>block</c>（id、type、wrapper_attributes）、<c>attrs</c>、<c>children</c>、<c>context</c>。
/// </summary>
public interface IBlockTemplateRenderer
{
    /// <summary>渲染。模板找不到或出错时返回空并记日志，不让整页失败。</summary>
    /// <param name="request">请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>HTML。</returns>
    ValueTask<Html> RenderAsync(BlockTemplateRequest request, CancellationToken cancellationToken = default);

    /// <summary>主题层叠里有没有这个区块的覆盖模板（<c>blocks/{命名空间}/{名字}.liquid</c>）：有的话管线用模板而不是 C# 渲染器。</summary>
    /// <param name="blockName">区块名。</param>
    /// <returns>有没有。</returns>
    bool HasThemeTemplate(string blockName) => false;
}
