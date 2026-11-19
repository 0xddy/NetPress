namespace NetPress.Blocks;

/// <summary>清洗时的上下文。</summary>
/// <param name="AllowUnfilteredHtml">提交者是否有 <c>html:unfiltered</c> 能力：原始 HTML 区块与富文本里的危险内容是否保留。</param>
public readonly record struct SanitizeContext(bool AllowUnfilteredHtml)
{
    /// <summary>预览或有权限的导入可以保留区块外观声明，同时继续清洗原始 HTML。</summary>
    public bool AllowCustomCss { get; init; }

    /// <summary>在插入外部区块之前移除不安全的地址属性。</summary>
    public bool DropUnsafeUrls { get; init; }
}

/// <summary>
/// 行内富文本的清洗：按白名单保留 <c>strong</c>、<c>em</c>、<c>a</c>、<c>code</c>、<c>mark</c>、<c>sub</c>、<c>sup</c>、<c>br</c> 等，
/// 去掉脚本、事件属性、危险协议。区块的富文本属性与富文本字段都走它。
/// </summary>
public interface IRichTextSanitizer
{
    /// <summary>清洗行内 HTML。</summary>
    /// <param name="html">提交的 HTML。</param>
    /// <returns>清洗后的 HTML。</returns>
    string SanitizeInline(string html);

    /// <summary>清洗文章区块内的行内对象和文字。已有扩展沿用自己的行内清洗策略。</summary>
    string SanitizeBlockInline(string html) => SanitizeInline(html);

    /// <summary>清洗一段块级 HTML（原始 HTML 区块、富文本字段里的段落）：允许常见块级标签，仍去掉脚本与事件属性。</summary>
    /// <param name="html">提交的 HTML。</param>
    /// <returns>清洗后的 HTML。</returns>
    string SanitizeBlock(string html);
}

/// <summary>保存前清洗区块树：核心区块的富文本属性按白名单清洗；原始 HTML 区块没有 <c>html:unfiltered</c> 能力时按块级白名单清洗。</summary>
public interface IBlockSanitizer
{
    /// <summary>清洗。</summary>
    /// <param name="tree">区块树。</param>
    /// <param name="context">上下文。</param>
    /// <returns>清洗后的区块树（内容不变时可能是同一实例）。</returns>
    BlockTree Sanitize(BlockTree tree, SanitizeContext context);
}
