using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>编辑图片页（照 WordPress image-edit.php 的 <c>wp_image_editor()</c>）的数据。</summary>
public sealed record MediaImageEditModel
{
    /// <summary>媒体。</summary>
    public required MediaItem Item { get; init; }

    /// <summary>原件地址：canvas 预览、没有脚本时的大图、保存后换图都用它。</summary>
    public required string Url { get; init; }

    /// <summary>当前宽（「原始尺寸 W × H」那一行，也是缩放框的上限）。</summary>
    public required int Width { get; init; }

    /// <summary>当前高。</summary>
    public required int Height { get; init; }

    /// <summary>编辑过、原件还留着，能还原（<see cref="MediaItem.CanRestore"/>）。</summary>
    public bool CanRestore { get; init; }

    /// <summary>没有权限时缺的能力（同内容编辑页：有这一项就渲染「没有权限」整页）。</summary>
    public IReadOnlyList<string>? Denied { get; init; }
}

/// <summary>
/// 编辑图片页（41 第 4 周）的数据与权限：按媒体内容做资源授权（能编辑这一条的人才能编辑图片），
/// 并给预览算出同 WordPress 的缩放比（<c>sizer</c>：最长边超过 600 时按 600 算）。
/// 真正的像素活在客户端 canvas 上做预览、在 <c>POST /api/v1/media/{id}/edit</c> 上落盘；
/// 这里只多做一件事：没有脚本时「还原图片」表单直接提交到本页，由 <see cref="RestoreAsync"/> 还原。
/// </summary>
public sealed class MediaImageEditService(AdminContext admin, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer)
{
    /// <summary>预览最长边几像素（同 WordPress image-edit.php 的 <c>$sizer</c>：<c>$big &gt; 600 ? 600 / $big : 1</c>）。</summary>
    public const int PreviewMax = 600;

    /// <summary>组装。</summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；不存在、不是媒体、不是量得出宽高的图片时为 <see langword="null"/>（页面给 404）。</returns>
    public async Task<MediaImageEditModel?> LoadAsync(long id, CancellationToken cancellationToken = default)
    {
        var item = await media.GetAsync(id, cancellationToken);
        // 同 WordPress：量不出宽高就没法编辑（image-edit.php 在这里 die「图片数据不存在。请重新上传图片。」）
        if (item is null || !item.IsImage || item.Width is not { } width || item.Height is not { } height || width <= 0 || height <= 0)
        {
            return null;
        }

        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != MediaContentType.Name)
        {
            return null;
        }

        var model = new MediaImageEditModel
        {
            Item = item,
            Url = media.UrlFor(item),
            Width = width,
            Height = height,
            CanRestore = item.CanRestore,
        };

        // 能力按这一条判（作者只能编辑自己上传的），和 POST /api/v1/media/{id}/edit 一致
        return await authorizer.CanAsync(admin.Principal, ContentOperation.Edit, content, cancellationToken)
            ? model
            : model with { Denied = [Capabilities.Content(MediaContentType.Name, Capabilities.Edit)] };
    }

    /// <summary>还原原始图片（没有脚本时的「还原图片」表单走这里；有脚本时走 <c>POST /api/v1/media/{id}/restore</c>）。</summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功为 <see langword="null"/>；不能还原时给一句能直接给用户看的话。</returns>
    public async Task<string?> RestoreAsync(long id, CancellationToken cancellationToken = default)
    {
        try
        {
            await media.RestoreOriginalAsync(id, cancellationToken);
            return null;
        }
        catch (ContentException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>预览的缩放比：最长边超过 <see cref="PreviewMax"/> 时缩到 600，否则 1（同 WordPress）。</summary>
    /// <param name="width">宽。</param>
    /// <param name="height">高。</param>
    /// <returns>比例，0 &lt; 值 ≤ 1。</returns>
    public static double Sizer(int width, int height)
    {
        var big = Math.Max(width, height);
        return big > PreviewMax ? PreviewMax / (double)big : 1d;
    }
}
