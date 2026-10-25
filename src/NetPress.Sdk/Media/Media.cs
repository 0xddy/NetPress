using NetPress.Hooks;

namespace NetPress.Media;

/// <summary>媒体内容类型。媒体是内容（<c>contents</c> 一行）加文件信息（<c>media_files</c> 一行）。</summary>
public static class MediaContentType
{
    /// <summary>类型名。</summary>
    public const string Name = "media";
}

/// <summary>一个派生尺寸的文件（随派生任务生成；没生成好之前回退到原图）。</summary>
/// <param name="Path">存储路径。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
/// <param name="MimeType">类型。</param>
public sealed record MediaVariant(string Path, int Width, int Height, string MimeType);

/// <summary>一个媒体：内容行的标题与作者，加文件信息。</summary>
public sealed record MediaItem
{
    /// <summary>内容 ID。</summary>
    public required long Id { get; init; }

    /// <summary>对外引用用的 UUID v7。</summary>
    public required Guid Uid { get; init; }

    /// <summary>标题。</summary>
    public required string Title { get; init; }

    /// <summary>替代文本。</summary>
    public string Alt { get; init; } = "";

    /// <summary>说明。</summary>
    public string? Caption { get; init; }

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

    /// <summary>上传者。</summary>
    public long? AuthorId { get; init; }

    /// <summary>原件的公开地址。</summary>
    public required string Url { get; init; }

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>是否图片。</summary>
    public bool IsImage => MimeType.StartsWith("image/", StringComparison.Ordinal);

    /// <summary>按值比较（派生尺寸按内容比）。</summary>
    /// <param name="other">另一个媒体。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(MediaItem? other) =>
        other is not null
        && Id == other.Id && Uid == other.Uid && Title == other.Title && Alt == other.Alt && Caption == other.Caption && FileName == other.FileName
        && Storage == other.Storage && Path == other.Path && MimeType == other.MimeType && Size == other.Size && Width == other.Width && Height == other.Height
        && Sha256 == other.Sha256 && FocalPoint == other.FocalPoint && AuthorId == other.AuthorId && Url == other.Url && CreatedAt == other.CreatedAt
        && Variants.Count == other.Variants.Count && Variants.All(v => other.Variants.TryGetValue(v.Key, out var variant) && variant == v.Value);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Uid, Path, Sha256, Title);
}

/// <summary>要上传的文件。</summary>
public sealed record MediaUpload
{
    /// <summary>原始文件名（用来取扩展名与默认标题；路径部分会被去掉）。</summary>
    public required string FileName { get; init; }

    /// <summary>文件内容。</summary>
    public required Stream Content { get; init; }

    /// <summary>调用方声称的类型；只作参考，真实类型按魔数识别。</summary>
    public string? ContentType { get; init; }

    /// <summary>标题；为空取文件名。</summary>
    public string? Title { get; init; }

    /// <summary>替代文本。</summary>
    public string? Alt { get; init; }

    /// <summary>说明。</summary>
    public string? Caption { get; init; }

    /// <summary>上传者。</summary>
    public long? AuthorId { get; init; }
}

/// <summary>媒体查询。不可变。</summary>
public sealed record MediaQuery
{
    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 40;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 200;

    /// <summary>标题或文件名包含。</summary>
    public string? Search { get; init; }

    /// <summary>类型前缀，如 <c>image/</c>。</summary>
    public string? MimePrefix { get; init; }

    /// <summary>上传者。</summary>
    public long? AuthorId { get; init; }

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

/// <summary>媒体钩子。</summary>
public static class MediaHooks
{
    /// <summary>接收上传前，可否决。</summary>
    public static readonly ActionHook<MediaUploading> Uploading = new("media.uploading");

    /// <summary>上传完成、已入库。</summary>
    public static readonly ActionHook<MediaUploaded> Uploaded = new("media.uploaded");

    /// <summary>删除后（文件已删）。</summary>
    public static readonly ActionHook<MediaItem> Deleted = new("media.deleted");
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
}

/// <summary>文件存储（20「媒体」）：本地磁盘，或 S3 兼容存储。每个 Shell 一份。</summary>
public interface IFileStore
{
    /// <summary>存储名，记在 <c>media_files.storage</c> 里。</summary>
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
