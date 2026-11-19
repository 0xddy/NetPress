using NetPress.Contents;

namespace NetPress.Rendering;

/// <summary>内容单页主区域里实际输出的一张图片。</summary>
/// <param name="Source">HTML 中解析出的图片地址。</param>
/// <param name="Alt">HTML 中解析出的替代文本。没有属性时为空。</param>
/// <param name="MediaId">可从渲染依赖及地址识别的媒体 ID。</param>
public sealed record ContentImage(string Source, string? Alt, long? MediaId = null);

/// <summary>内容图片及渲染用到的依赖标签。</summary>
/// <param name="Images">单页主区域及正文分页实际输出的图片，装饰、隐藏和模板中的内容不计。</param>
/// <param name="CacheTags">渲染报告的内容、媒体与数据源依赖标签。</param>
public sealed record ContentImageOutput(IReadOnlyList<ContentImage> Images, IReadOnlyList<string> CacheTags);

/// <summary>以匿名访客及活动主题渲染指定内容快照，在进程内观察图片属性，无须回访页面或下载图片。</summary>
public interface IContentImageRenderer
{
    /// <summary>观察正文与特色图的输出；调用方负责授权读取传入内容的编辑快照。</summary>
    /// <param name="content">已保存内容或获授权的草稿快照。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>实际图片及依赖标签。</returns>
    ValueTask<ContentImageOutput> RenderAsync(Content content, CancellationToken cancellationToken = default);
}
