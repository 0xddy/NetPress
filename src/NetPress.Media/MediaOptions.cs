namespace NetPress.Media;

/// <summary>媒体子系统的宿主级选项（配置节 <c>Media</c>）。</summary>
public sealed class MediaOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Media";

    /// <summary>原件与派生文件的本地目录；宿主给数据目录下的 <c>uploads</c>。</summary>
    public string? UploadsDirectory { get; set; }

    /// <summary>公开路径前缀：<c>/media/2026/10/cover.jpg</c>。</summary>
    public string PublicPath { get; set; } = "/media";

    /// <summary>单个文件的大小上限（字节）。</summary>
    public long MaxSize { get; set; } = 20 * 1024 * 1024;

    /// <summary>允许的类型（按魔数识别出来的）。</summary>
    public ISet<string> AllowedTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "image/jpeg", "image/png", "image/gif", "image/webp", "image/avif", "application/pdf", "audio/mpeg", "audio/ogg", "video/mp4", "text/vtt", "application/zip",
    };

    /// <summary>是否允许 SVG（默认禁止；开启后仍只按原样存储，清洗随后加入）。</summary>
    public bool AllowSvg { get; set; }
}
