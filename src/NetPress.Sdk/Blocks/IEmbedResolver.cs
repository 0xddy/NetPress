namespace NetPress.Blocks;

/// <summary>一个嵌入的解析结果。</summary>
/// <param name="Provider">提供者名（<c>bilibili</c>、<c>youtube</c>、<c>vimeo</c>…）。</param>
/// <param name="Html">可直接输出的嵌入 HTML（由核心按提供者模板生成，不是用户给的）。</param>
/// <param name="Title">标题；没有为空。</param>
/// <param name="Url">规范化后的地址。</param>
public sealed record EmbedResult(string Provider, Html Html, string? Title, string Url)
{
    /// <summary>提供者支持静音循环背景时的 HTTPS 播放器地址。</summary>
    public string? BackgroundPlayerUrl { get; init; }
}

/// <summary>
/// 把一个地址解析成嵌入：按已知提供者的规则生成 iframe，本站公开文章通过本地路由与存储核对；不认识的地址降级为链接。
/// 编辑器调用 <c>POST /api/v1/embeds</c> 后只保存规范地址和提供者；前台按当前公开状态重新生成，不信任存储里的 HTML。
/// </summary>
public interface IEmbedResolver
{
    /// <summary>解析；不认识的地址返回 <see langword="null"/>。</summary>
    /// <param name="url">地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken = default);
}
