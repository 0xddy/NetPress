using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Media;

/// <summary>媒体内容类型。媒体是内容（<c>contents</c> 一行）加文件信息（<c>media_files</c> 一行）。</summary>
public static class MediaContentType
{
    /// <summary>类型名。</summary>
    public const string Name = "media";

    /// <summary>附件描述的内容字段名，独立于图片说明。</summary>
    public const string DescriptionField = "media_description";

    /// <summary>音频艺术家字段。</summary>
    public const string ArtistField = "media_artist";

    /// <summary>音频专辑字段。</summary>
    public const string AlbumField = "media_album";

    /// <summary>音频发行年份字段。</summary>
    public const string YearField = "media_year";

    /// <summary>音频曲目编号字段，可包含总曲目数，如 3/12。</summary>
    public const string TrackNumberField = "media_track_number";

    /// <summary>音频流派字段。</summary>
    public const string GenreField = "media_genre";

    /// <summary>音频时长字段，单位为秒。</summary>
    public const string DurationField = "media_duration";

    /// <summary>只改媒体描述字段，保留其余字段和用于并发检查的内容版本。</summary>
    /// <param name="draft">媒体草稿。</param>
    /// <param name="description">描述原文，空或 null 时清除。</param>
    /// <returns>描述有变动时的新草稿。</returns>
    public static ContentDraft WithDescription(ContentDraft draft, string? description)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Type != Name)
        {
            throw new ArgumentException("只有媒体内容可以设置附件描述。", nameof(draft));
        }

        if (string.IsNullOrEmpty(description) ? !draft.Fields.ContainsKey(DescriptionField)
            : string.Equals(draft.Fields.GetText(DescriptionField), description, StringComparison.Ordinal))
        {
            return draft;
        }

        var fields = draft.Fields.ToDictionary(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(description))
        {
            fields.Remove(DescriptionField);
        }
        else
        {
            fields[DescriptionField] = JsonSerializer.SerializeToElement(description, BlockTreeJsonContext.Default.String);
        }

        return draft with { Fields = fields };
    }
}

/// <summary>一个派生尺寸的文件（随派生任务生成；没生成好之前回退到原图）。</summary>
/// <param name="Path">存储路径。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
/// <param name="MimeType">类型。</param>
public sealed record MediaVariant(string Path, int Width, int Height, string MimeType);

/// <summary>音频封面对应的独立图片附件；删除音频不会删除这张可复用的图片。</summary>
/// <param name="Id">图片附件 ID。</param>
/// <param name="Url">图片原件地址。</param>
/// <param name="Alt">替代文字。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
public sealed record MediaArtwork(long Id, string Url, string Alt, int? Width, int? Height);

/// <summary>一个媒体：内容行的标题与作者，加文件信息。</summary>
public sealed record MediaItem
{
    /// <summary>内容 ID。</summary>
    public required long Id { get; init; }

    /// <summary>对外引用用的 UUID v7。</summary>
    public required Guid Uid { get; init; }

    /// <summary>标题。</summary>
    public required string Title { get; init; }

    /// <summary>内容行的 slug：附件页 <c>/attachment/{slug}</c> 按它路由。</summary>
    public string Slug { get; init; } = "";

    /// <summary>替代文本。</summary>
    public string Alt { get; init; } = "";

    /// <summary>说明。</summary>
    public string? Caption { get; init; }

    /// <summary>附件的独立描述，按作者输入的文字保存。</summary>
    public string? Description { get; init; }

    /// <summary>音频艺术家；其他类型或没有标签时为空。</summary>
    public string? Artist { get; init; }

    /// <summary>音频专辑；其他类型或没有标签时为空。</summary>
    public string? Album { get; init; }

    /// <summary>音频发行年份；无法解析时为空。</summary>
    public int? Year { get; init; }

    /// <summary>音频曲目编号，保留非数字编号和总曲目数。</summary>
    public string? TrackNumber { get; init; }

    /// <summary>音频流派。</summary>
    public string? Genre { get; init; }

    /// <summary>音频时长（秒）；无法解析时为空。</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>音频封面，读取附件时批量解析；不存在或已经删除时为空。</summary>
    public MediaArtwork? Artwork { get; init; }

    /// <summary>上传时的文件名（已清洗）。</summary>
    public required string FileName { get; init; }

    /// <summary>存储名，如 <c>local</c>。</summary>
    public required string Storage { get; init; }

    /// <summary>存储内路径，如 <c>2026/10/cover.webp</c>。</summary>
    public required string Path { get; init; }

    /// <summary>按魔数识别出来的类型。</summary>
    public required string MimeType { get; init; }

    /// <summary>字节数。</summary>
    public long Size { get; init; }

    /// <summary>宽（图片）。</summary>
    public int? Width { get; init; }

    /// <summary>高（图片）。</summary>
    public int? Height { get; init; }

    /// <summary>SHA-256（小写十六进制）。</summary>
    public required string Sha256 { get; init; }

    /// <summary>焦点（0–1）。</summary>
    public (double X, double Y)? FocalPoint { get; init; }

    /// <summary>派生尺寸。</summary>
    public IReadOnlyDictionary<string, MediaVariant> Variants { get; init; } = new Dictionary<string, MediaVariant>(StringComparer.Ordinal);

    /// <summary>动画 GIF 的伴生视频地址；没有生成时为空。</summary>
    public string? AnimatedVideoUrl { get; init; }

    /// <summary>动画 GIF 的伴生视频海报地址。</summary>
    public string? AnimatedVideoPosterUrl { get; init; }

    /// <summary>上传者。</summary>
    public long? AuthorId { get; init; }

    /// <summary>「上传至」：挂在哪条内容下（从编辑器里上传时记下的那篇；同 WordPress 附件的 <c>post_parent</c>）；<see langword="null"/> 未附加。那条内容删了会自动解开。</summary>
    public long? AttachedTo { get; init; }

    /// <summary>附件页是否接受新评论。</summary>
    public bool CommentsOpen { get; init; } = true;

    /// <summary>编辑图片前的原件路径；编辑过（<c>Path</c> 已是另存的 <c>-e{时间戳}</c> 文件）才有，「还原原始图片」靠它；没编辑过为 <see langword="null"/>。</summary>
    public string? OriginalPath { get; init; }

    /// <summary>原件的公开地址。</summary>
    public required string Url { get; init; }

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>是否图片。</summary>
    public bool IsImage => MimeType.StartsWith("image/", StringComparison.Ordinal);

    /// <summary>编辑过图片、原件还留着，可以还原。</summary>
    public bool CanRestore => OriginalPath is not null;

    /// <summary>按值比较（派生尺寸按内容比）。</summary>
    /// <param name="other">另一个媒体。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(MediaItem? other) =>
        other is not null
        && Id == other.Id && Uid == other.Uid && Title == other.Title && Slug == other.Slug && Alt == other.Alt && Caption == other.Caption && Description == other.Description && FileName == other.FileName
        && Storage == other.Storage && Path == other.Path && MimeType == other.MimeType && Size == other.Size && Width == other.Width && Height == other.Height
        && Sha256 == other.Sha256 && FocalPoint == other.FocalPoint && AuthorId == other.AuthorId && AttachedTo == other.AttachedTo && OriginalPath == other.OriginalPath
        && Url == other.Url && CreatedAt == other.CreatedAt && CommentsOpen == other.CommentsOpen
        && Artist == other.Artist && Album == other.Album && Year == other.Year && TrackNumber == other.TrackNumber && Genre == other.Genre
        && DurationSeconds == other.DurationSeconds && Artwork == other.Artwork
        && AnimatedVideoUrl == other.AnimatedVideoUrl && AnimatedVideoPosterUrl == other.AnimatedVideoPosterUrl
        && Variants.Count == other.Variants.Count && Variants.All(v => other.Variants.TryGetValue(v.Key, out var variant) && variant == v.Value);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Uid, Path, Sha256, Title, CommentsOpen);
}

/// <summary>要上传的文件。</summary>
public sealed record MediaUpload
{
    /// <summary>导入附件时随媒体内容提交的稳定来源键，常规上传留空。</summary>
    public string? ImportKey { get; init; }

    /// <summary>原始文件名（用来取扩展名与默认标题；路径部分会被去掉）。</summary>
    public required string FileName { get; init; }

    /// <summary>文件内容。</summary>
    public required Stream Content { get; init; }

    /// <summary>调用方声称的类型；只作参考，真实类型按魔数识别。</summary>
    public string? ContentType { get; init; }

    /// <summary>标题；为空时优先音频标签，再用文件名。</summary>
    public string? Title { get; init; }

    /// <summary>替代文本。</summary>
    public string? Alt { get; init; }

    /// <summary>说明。</summary>
    public string? Caption { get; init; }

    /// <summary>附件的独立描述，按作者输入的文字保存。</summary>
    public string? Description { get; init; }

    /// <summary>经典媒体界面显式请求按音频标签生成默认描述；普通 SDK 和 REST 上传默认为否。</summary>
    public bool GenerateAudioDescription { get; init; }

    /// <summary>上传时提取独立音频封面；批量导入可延后到全部图片已导入，再调用补全接口。</summary>
    public bool ExtractEmbeddedArtwork { get; init; } = true;

    /// <summary>上传调用方已确认操作者具有 html:unfiltered 能力，允许原生清单中的 HTML/JavaScript 文件；默认为否。</summary>
    public bool AllowUnfilteredHtml { get; init; }

    /// <summary>上传者。</summary>
    public long? AuthorId { get; init; }

    /// <summary>「上传至」：从哪条内容的编辑器里上传的（同 WordPress 的 <c>post_parent</c>）；内容要存在且不是媒体，否则上传被拒。</summary>
    public long? AttachedTo { get; init; }
}

/// <summary>媒体查询。不可变。</summary>
public sealed record MediaQuery
{
    /// <summary>只取指定媒体，筛选先于总数统计与分页。</summary>
    public IReadOnlyList<long> Ids { get; init; } = [];

    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 40;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 200;

    /// <summary>标题或文件名包含。</summary>
    public string? Search { get; init; }

    /// <summary>类型前缀，如 <c>image/</c>。</summary>
    public string? MimePrefix { get; init; }

    /// <summary>允许的 MIME 前缀，匹配其中任一项。未指定时不增加筛选条件。</summary>
    public IReadOnlyList<string>? MimePrefixes { get; init; }

    /// <summary>上传者。</summary>
    public long? AuthorId { get; init; }

    /// <summary>只要挂在这条内容下的（「上传至」）。</summary>
    public long? AttachedTo { get; init; }

    /// <summary>按媒体标题排序；默认按上传时间。</summary>
    public bool OrderByTitle { get; init; }

    /// <summary>按附件手动顺序，再按 ID 排序；用于原生图库/播放列表，优先于标题排序。</summary>
    public bool OrderBySortOrder { get; init; }

    /// <summary>升序；默认降序。相同值再按媒体 ID 同向排序。</summary>
    public bool Ascending { get; init; }

    /// <summary>只要没挂在任何内容下的（WordPress 媒体库的「未附加」）。</summary>
    public bool Unattached { get; init; }

    /// <summary>按当前请求身份在数据库计数与分页前过滤不可见父内容下的附件。</summary>
    public bool EnforceParentVisibility { get; init; }

    /// <summary>只要这一年的（按站点时区的上传时间）；与 <see cref="Month"/> 一起用。</summary>
    public int? Year { get; init; }

    /// <summary>只要这一月的（1–12，按站点时区）；要配 <see cref="Year"/>。</summary>
    public int? Month { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>分页。</summary>
    /// <param name="page">页码。</param>
    /// <param name="size">每页条数。</param>
    /// <returns>查询。</returns>
    public MediaQuery Paged(int page, int size = DefaultPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        return this with { Page = page, PageSize = Math.Min(size, MaxPageSize) };
    }
}

/// <summary>一页媒体。</summary>
/// <param name="Items">本页媒体。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record MediaPage(IReadOnlyList<MediaItem> Items, int Page, int PageSize, int Total)
{
    /// <summary>总页数。</summary>
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

/// <summary>上传的结果。</summary>
public sealed record MediaSaveResult
{
    private MediaSaveResult()
    {
    }

    /// <summary>是否没存成（类型不允许、太大、被否决）。</summary>
    public bool Vetoed => Item is null;

    /// <summary>存好的媒体；没存成为 <see langword="null"/>。</summary>
    public MediaItem? Item { get; private init; }

    /// <summary>原因；成功时为空。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="item">媒体。</param>
    /// <returns>结果。</returns>
    public static MediaSaveResult Saved(MediaItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new MediaSaveResult { Item = item };
    }

    /// <summary>没存成。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>结果。</returns>
    public static MediaSaveResult Rejected(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return new MediaSaveResult { Messages = messages };
    }
}

/// <summary>接收上传前，可否决：类型已识别、大小已知、文件名已清洗。</summary>
/// <param name="FileName">清洗后的文件名。</param>
/// <param name="MimeType">按魔数识别的类型。</param>
/// <param name="Size">字节数。</param>
/// <param name="AuthorId">上传者。</param>
public sealed record MediaUploading(string FileName, string MimeType, long Size, long? AuthorId) : VetoableArgs;

/// <summary>上传完成、已入库。</summary>
/// <param name="Item">媒体。</param>
public sealed record MediaUploaded(MediaItem Item);

/// <summary>媒体资料或归属更新后的前后快照。</summary>
/// <param name="Before">更新前的媒体。</param>
/// <param name="After">更新后的媒体。</param>
public sealed record MediaUpdated(MediaItem Before, MediaItem After);

/// <summary>媒体钩子。</summary>
public static class MediaHooks
{
    /// <summary>接收上传前，可否决。相当于 WordPress 的 <c>wp_handle_upload_prefilter</c>。</summary>
    public static readonly ActionHook<MediaUploading> Uploading = new("media.uploading");

    /// <summary>上传完成、已入库。相当于 WordPress 的 <c>add_attachment</c>。</summary>
    public static readonly ActionHook<MediaUploaded> Uploaded = new("media.uploaded");

    /// <summary>媒体资料、附件归属或文件表示改变后，数据已经持久化时调用。</summary>
    public static readonly ActionHook<MediaUpdated> Updated = new("media.updated");

    /// <summary>动态图库渲染所用的附件集合标签。</summary>
    /// <param name="contentId">所属内容 ID。</param>
    /// <returns>依赖标签。</returns>
    public static string AttachmentCollectionTag(long contentId) => FormattableString.Invariant($"media-attachments:{contentId}");

    /// <summary>编辑图片或还原原图之后：原件已换、派生尺寸已重做（缓存与 CDN 该失效了）。</summary>
    public static readonly ActionHook<MediaItem> Edited = new("media.edited");

    /// <summary>删除后（文件已删）。相当于 WordPress 的 <c>delete_attachment</c>。</summary>
    public static readonly ActionHook<MediaItem> Deleted = new("media.deleted");
}

/// <summary>媒体库里有上传记录的一个月（站点时区），媒体库「所有日期」下拉用。</summary>
/// <param name="Year">年。</param>
/// <param name="Month">月（1–12）。</param>
/// <param name="Count">这个月的媒体数。</param>
public sealed record MediaMonth(int Year, int Month, int Count);

/// <summary>裁剪：原图像素坐标，左上角与宽高。</summary>
/// <param name="X">左边距。</param>
/// <param name="Y">上边距。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
public sealed record ImageCrop(int X, int Y, int Width, int Height);

/// <summary>缩放到的尺寸（只缩小，不放大）。</summary>
/// <param name="Width">目标宽。</param>
/// <param name="Height">目标高。</param>
public sealed record ImageScale(int Width, int Height);

/// <summary>翻转方向。</summary>
public enum ImageFlip
{
    /// <summary>水平翻转（左右镜像）。</summary>
    Horizontal,

    /// <summary>垂直翻转（上下镜像）。</summary>
    Vertical,
}

/// <summary>编辑图片的一步，四选一（同 WordPress image-edit 的 history：<c>c</c> 裁剪、<c>r</c> 旋转、<c>f</c> 翻转，加缩放）。按顺序作用在前一步的结果上。</summary>
public sealed record ImageOperation
{
    /// <summary>按顺时针角度校正图像，用于区块媒体编辑器的旋转标尺。</summary>
    public double? RotationDegrees { get; init; }
    /// <summary>裁剪。</summary>
    public ImageCrop? Crop { get; init; }

    /// <summary>旋转角度：同 WordPress 的 <c>r</c>——90 向左（逆时针）、-90 向右（顺时针）、180。</summary>
    public int? Rotate { get; init; }

    /// <summary>翻转。</summary>
    public ImageFlip? Flip { get; init; }

    /// <summary>缩放。</summary>
    public ImageScale? Scale { get; init; }

    /// <summary>恰好给了一样，且数值合法（裁剪宽高为正、旋转是 ±90 / 180、缩放宽高为正）。</summary>
    public bool IsValid =>
        (Crop is not null ? 1 : 0) + (Rotate is not null ? 1 : 0) + (RotationDegrees is not null ? 1 : 0) + (Flip is not null ? 1 : 0) + (Scale is not null ? 1 : 0) == 1
        && (Crop is null || (Crop.X >= 0 && Crop.Y >= 0 && Crop.Width > 0 && Crop.Height > 0))
        && (Rotate is null || Rotate is 90 or -90 or 180 or -180 or 270)
        && (RotationDegrees is null || RotationDegrees is >= -360 and <= 360 and not 0)
        && (Scale is null || (Scale.Width > 0 && Scale.Height > 0));
}

/// <summary>编辑的结果作用到哪些尺寸（WordPress 的「应用更改到」）。</summary>
public enum ImageEditTarget
{
    /// <summary>所有图片尺寸：原件另存，派生全部重做。</summary>
    All,

    /// <summary>只有缩略图：原件不动，只按编辑结果重出缩略图。</summary>
    Thumbnail,

    /// <summary>除缩略图外全部：原件另存、派生重做，缩略图留原来的。</summary>
    AllButThumbnail,
}

/// <summary>一次图片编辑。</summary>
/// <param name="Operations">按顺序的步骤，至少一步。</param>
/// <param name="Target">作用到哪些尺寸。</param>
public sealed record ImageEdit(IReadOnlyList<ImageOperation> Operations, ImageEditTarget Target = ImageEditTarget.All);

/// <summary>另存图像时要覆盖的媒体资料；未赋值的字段沿用来源附件。</summary>
/// <param name="Title">标题。</param>
/// <param name="Alt">替代文字。</param>
/// <param name="Caption">说明文字。</param>
/// <param name="Description">描述。</param>
public sealed record ImageCopyMetadata(string? Title, string? Alt, string? Caption, string? Description)
{
    /// <summary>更新音频艺术家；null 不改，空字符串清除。</summary>
    public string? Artist { get; init; }

    /// <summary>更新音频专辑；null 不改，空字符串清除。</summary>
    public string? Album { get; init; }

    /// <summary>更新附件页的评论开关；null 保留现有设置。</summary>
    public bool? CommentsOpen { get; init; }
}

/// <summary>媒体库可选能力：将图像变换结果存为新附件。</summary>
public interface IMediaImageCopies
{
    /// <summary>该类型是否支持像素编辑。</summary>
    /// <param name="mimeType">输入图像的 MIME 类型。</param>
    /// <returns>是否支持。</returns>
    bool SupportsImageCopy(string mimeType);

    /// <summary>只改资料时更新已有附件，标题、描述与文件资料一并保存。</summary>
    /// <param name="id">附件 ID。</param>
    /// <param name="metadata">要覆盖的资料。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存后的附件。</returns>
    Task<MediaItem> UpdateDetailsAsync(long id, ImageCopyMetadata metadata, CancellationToken cancellationToken = default);

    /// <summary>变换来源附件的像素并走正常上传管线，保留来源附件及其派生文件。</summary>
    /// <param name="source">来源附件。</param>
    /// <param name="operations">按执行顺序排列的变换。</param>
    /// <param name="metadata">新附件的资料。</param>
    /// <param name="authorId">操作用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>上传结果。</returns>
    Task<MediaSaveResult> CreateEditedCopyAsync(MediaItem source, IReadOnlyList<ImageOperation> operations, ImageCopyMetadata metadata, long? authorId, CancellationToken cancellationToken = default);
}

/// <summary>媒体库：上传、查询、删除、取地址（17「数据访问规则」）。请求作用域服务。</summary>
public interface IMediaLibrary
{
    /// <summary>上传：识别类型、校验大小与类型、<c>Media.Uploading</c>（可否决）、写存储、建 <c>media</c> 内容与文件行、<c>Media.Uploaded</c>。</summary>
    /// <param name="upload">文件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<MediaSaveResult> UploadAsync(MediaUpload upload, CancellationToken cancellationToken = default);

    /// <summary>按 ID 读取。</summary>
    /// <param name="id">媒体（内容）ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>媒体；不存在为 <see langword="null"/>。</returns>
    Task<MediaItem?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>音频尚未选择封面时从原文件补全；复用相同图片，不覆盖已有封面或手改资料。</summary>
    /// <param name="id">音频附件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>当前附件；不存在时为空。不提供提取能力的实现保留当前资料。</returns>
    Task<MediaItem?> EnsureAudioArtworkAsync(long id, CancellationToken cancellationToken = default) => GetAsync(id, cancellationToken);

    /// <summary>一批媒体（列表页取特色图）。</summary>
    /// <param name="ids">媒体 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>ID → 媒体；不存在的不在结果里。</returns>
    Task<IReadOnlyDictionary<long, MediaItem>> ForIdsAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default);

    /// <summary>查询一页，最新的在前。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    Task<MediaPage> QueryAsync(MediaQuery query, CancellationToken cancellationToken = default);

    /// <summary>改标题、替代文本、说明。</summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="title">标题；<see langword="null"/> 不改。</param>
    /// <param name="alt">替代文本；<see langword="null"/> 不改。</param>
    /// <param name="caption">说明；<see langword="null"/> 不改。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改后的媒体。</returns>
    Task<MediaItem> UpdateAsync(long id, string? title = null, string? alt = null, string? caption = null, CancellationToken cancellationToken = default);

    /// <summary>删除媒体：文件与派生文件一并删除，引用它的特色图清空，触发 <c>Media.Deleted</c>。</summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>某个尺寸的地址；派生文件还没生成（或不是图片）时回退到原件。</summary>
    /// <param name="item">媒体。</param>
    /// <param name="size">尺寸名；<see langword="null"/> 为原件。</param>
    /// <returns>地址。</returns>
    string UrlFor(MediaItem item, string? size = null);

    /// <summary>
    /// 按当前的「媒体」设置重做派生尺寸：原件还在就重新缩，不再需要的旧派生文件删掉，<c>Variants</c> 整列重写。
    /// 「媒体」设置改了之后由任务 <c>media.regenerate</c> 调用。
    /// </summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>重做后的媒体；不存在为 <see langword="null"/>（不是图片、原件丢了时原样返回）。</returns>
    Task<MediaItem?> RegenerateAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>媒体库里有上传记录的月份（站点时区），最近的在前；「所有日期」下拉用。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>月份与各月条数。</returns>
    Task<IReadOnlyList<MediaMonth>> MonthsAsync(CancellationToken cancellationToken = default);

    /// <summary>「上传至」：把媒体挂到一条内容下，或解开（WordPress 的附加 / 分离）。</summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="contentId">内容 ID；<see langword="null"/> 解开。内容要存在且不是媒体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改后的媒体。</returns>
    /// <exception cref="Contents.ContentNotFoundException">媒体或内容不存在。</exception>
    /// <exception cref="Contents.ContentException">内容是媒体。</exception>
    Task<MediaItem> AttachAsync(long id, long? contentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 编辑图片（同 WordPress image-edit）：按步骤裁剪 / 旋转 / 翻转 / 缩放。作用到所有尺寸时原件另存为 <c>{主干}-e{时间戳}.{扩展名}</c>、
    /// 第一次编辑留下的原件记在 <c>OriginalPath</c>（可还原），派生尺寸按目标重做；只作用到缩略图时原件不动。之后触发 <c>Media.Edited</c>。
    /// </summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="edit">步骤与作用范围。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>编辑后的媒体。</returns>
    /// <exception cref="Contents.ContentNotFoundException">媒体不存在。</exception>
    /// <exception cref="Contents.ContentException">不是能编辑的图片、步骤不合法、裁剪越界、原件丢了或解不开。</exception>
    Task<MediaItem> EditImageAsync(long id, ImageEdit edit, CancellationToken cancellationToken = default);

    /// <summary>还原原始图片：换回 <c>OriginalPath</c> 的原件、删掉编辑另存的文件、派生尺寸重做；之后触发 <c>Media.Edited</c>。没编辑过就原样返回。</summary>
    /// <param name="id">媒体 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>还原后的媒体。</returns>
    /// <exception cref="Contents.ContentNotFoundException">媒体不存在。</exception>
    /// <exception cref="Contents.ContentException">原件丢了。</exception>
    Task<MediaItem> RestoreOriginalAsync(long id, CancellationToken cancellationToken = default);
}

/// <summary>文件存储。插件可在 <c>ConfigureServices</c> 中用 <c>AddKeyedSingleton&lt;IFileStore, TStore&gt;</c> 登记每个 Shell 的具名实现。</summary>
public interface IFileStore
{
    /// <summary>稳定存储名，与具名服务键相同。使用不超过 50 个小写 ASCII 字母、数字、点、连字符或下划线，首字符为字母或数字。</summary>
    string Name { get; }

    /// <summary>写入（已存在则覆盖）。</summary>
    /// <param name="path">存储内路径（正斜杠分隔）。</param>
    /// <param name="content">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default);

    /// <summary>打开读取。</summary>
    /// <param name="path">存储内路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>流；不存在为 <see langword="null"/>。调用方负责释放。</returns>
    Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>是否存在。</summary>
    /// <param name="path">存储内路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在为 <see langword="true"/>。</returns>
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>删除（不存在也算成功）。</summary>
    /// <param name="path">存储内路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    Task DeleteAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>公开地址（站点相对或绝对）。</summary>
    /// <param name="path">存储内路径。</param>
    /// <returns>地址。</returns>
    string PublicUrl(string path);
}

/// <summary>取得本站的默认媒体存储，或按已有文件记录中的名称取得其存储。</summary>
public interface IFileStoreResolver
{
    /// <summary>供新建附件写入的存储，由 <c>Media:Storage</c> 选择。</summary>
    IFileStore Default { get; }

    /// <summary>取得指定存储。</summary>
    /// <param name="name">文件记录中的存储名。</param>
    /// <returns>本站注册的存储实例。</returns>
    /// <exception cref="InvalidOperationException">本站未注册指定存储。</exception>
    IFileStore GetRequired(string name);
}

/// <summary>支持原子创建的文件存储，用于并发上传时保留双方的原件。</summary>
public interface IAtomicFileStore : IFileStore
{
    /// <summary>创建新对象。返回 false 表示名称已占用或另一写者赢得竞争；已有字节保持原样。</summary>
    /// <param name="path">存储内路径。</param>
    /// <param name="content">从当前位置读取的内容，仍由调用方释放。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<bool> TryCreateAsync(string path, Stream content, CancellationToken cancellationToken = default);
}

/// <summary>一个注册的图片尺寸。</summary>
/// <param name="Name">尺寸名，如 <c>thumbnail</c>。</param>
/// <param name="Width">最大宽；0 不限。</param>
/// <param name="Height">最大高；0 不限。</param>
/// <param name="Crop">是否裁到正好这个尺寸（否则等比缩放到框内）。</param>
public sealed record ImageSize(string Name, int Width, int Height, bool Crop)
{
    /// <summary>注册它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>图片尺寸注册表：核心预置缩略图 / 中 / 大，主题与插件按需添加；派生文件由后台任务生成。冻结后只读。</summary>
public interface IImageSizeRegistry : IRegistry
{
    /// <summary>全部尺寸。</summary>
    IReadOnlyList<ImageSize> All { get; }

    /// <summary>注册一个尺寸；同名已存在则失败。</summary>
    /// <param name="name">尺寸名。</param>
    /// <param name="width">最大宽。</param>
    /// <param name="height">最大高。</param>
    /// <param name="crop">是否裁剪。</param>
    void Add(string name, int width, int height, bool crop = false);

    /// <summary>按名查找。</summary>
    /// <param name="name">尺寸名。</param>
    /// <returns>尺寸；没有为 <see langword="null"/>。</returns>
    ImageSize? Find(string name);
}

/// <summary>一个派生尺寸缩好的图片。</summary>
/// <param name="Content">编码后的文件内容。</param>
/// <param name="Width">实际宽。</param>
/// <param name="Height">实际高。</param>
/// <param name="MimeType">输出类型（jpeg / png / webp 按原格式；gif 取第一帧出 png）。</param>
public sealed record ImageResizeResult(ReadOnlyMemory<byte> Content, int Width, int Height, string MimeType);

/// <summary>一次派生的结果：方向转正后的原图宽高，加缩好的各档。</summary>
/// <param name="SourceWidth">原图宽（EXIF 方向转正后；0 表示没解开）。</param>
/// <param name="SourceHeight">原图高（EXIF 方向转正后）。</param>
/// <param name="Sizes">尺寸名 → 缩好的图片；跳过的档（会放大、解不开）不在里面。</param>
public sealed record ImageResizeSet(int SourceWidth, int SourceHeight, IReadOnlyDictionary<string, ImageResizeResult> Sizes)
{
    /// <summary>什么都没缩。</summary>
    public static ImageResizeSet Empty { get; } = new(0, 0, new Dictionary<string, ImageResizeResult>(StringComparer.Ordinal));
}

/// <summary>
/// 图像缩放（20「媒体」）：把原图按注册的尺寸缩成派生文件。每个 Shell 一份，插件可以注册自己的实现换掉核心的 SkiaSharp 版。
/// </summary>
public interface IImageResizer
{
    /// <summary>这个类型能不能缩（SVG、AVIF/HEIC、音视频不行）。</summary>
    /// <param name="mimeType">按魔数识别出来的类型。</param>
    /// <returns>能缩为 <see langword="true"/>。</returns>
    bool Supports(string mimeType);

    /// <summary>解码一次、EXIF 方向转正，再按每一档缩放。不放大：原图比目标小的那一档不出文件（同 WordPress）。</summary>
    /// <param name="source">原图内容。</param>
    /// <param name="mimeType">按魔数识别出来的类型。</param>
    /// <param name="sizes">要缩的档（宽或高为 0 表示那一边不限）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；类型不支持或解不开时为 <see cref="ImageResizeSet.Empty"/>。</returns>
    Task<ImageResizeSet> ResizeAsync(ReadOnlyMemory<byte> source, string mimeType, IReadOnlyList<ImageSize> sizes, CancellationToken cancellationToken = default);

    /// <summary>编辑：解码一次、EXIF 方向转正，再按顺序裁剪 / 旋转 / 翻转 / 缩放（缩放只缩小），按原格式编码。</summary>
    /// <param name="source">原图内容。</param>
    /// <param name="mimeType">按魔数识别出来的类型。</param>
    /// <param name="operations">步骤（都要 <see cref="ImageOperation.IsValid"/>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；类型不支持、解不开或裁剪越界时为 <see langword="null"/>。</returns>
    Task<ImageResizeResult?> TransformAsync(ReadOnlyMemory<byte> source, string mimeType, IReadOnlyList<ImageOperation> operations, CancellationToken cancellationToken = default);
}

/// <summary>核心预置的尺寸名。</summary>
public static class ImageSizes
{
    /// <summary>缩略图：150×150 裁剪。</summary>
    public const string Thumbnail = "thumbnail";

    /// <summary>中：最大 300×300。</summary>
    public const string Medium = "medium";

    /// <summary>大：最大 1024×1024。</summary>
    public const string Large = "large";
}
