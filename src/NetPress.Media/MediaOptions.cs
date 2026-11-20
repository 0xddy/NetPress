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

    /// <summary>允许的类型；内容与格式家族优先，普通下载附件沿原生扩展名规则。HTML/JS 还需调用方的明确权限。</summary>
    public ISet<string> AllowedTypes { get; } = new HashSet<string>(NativeMediaTypes.MimeTypes, StringComparer.Ordinal)
    {
        "audio/mp4",
    };

    /// <summary>是否允许 SVG（默认禁止；开启后只存储清洗过的静态矢量图）。</summary>
    public bool AllowSvg { get; set; }

    /// <summary>新上传使用的具名存储。默认 <c>local</c>，也可选择配置好的 <c>s3</c> 或插件注册的名称。</summary>
    public string Storage { get; set; } = "local";

    /// <summary>配置后即使当前写入本地，也可继续读取已入库的 S3 媒体。</summary>
    public S3MediaOptions S3 { get; } = new();
}

/// <summary>S3 兼容对象存储。凭证按 AWS SDK 的标准凭证链提供。</summary>
public sealed class S3MediaOptions
{
    public string? Bucket { get; set; }
    public string Region { get; set; } = "us-east-1";
    public string? Endpoint { get; set; }
    public string? PublicBaseUrl { get; set; }
    public string? KeyPrefix { get; set; }
    public bool? ForcePathStyle { get; set; }
}
