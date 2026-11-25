namespace NetPress.Data.Entities;

/// <summary>站点设置：名称、主域名、区域性、时区。单站点，只有一行；<see cref="Uid"/> 用于导出导入时识别来源。</summary>
public sealed class SiteRecord : ITimestamped, IVersioned
{
    /// <summary>内部主键，自增。</summary>
    public long Id { get; set; }

    /// <summary>对外引用用的 UUID v7，用于导出导入与跨站同步。</summary>
    public Guid Uid { get; set; }

    /// <summary>站点名。</summary>
    public required string Name { get; set; }

    /// <summary>站点描述（副标题）。</summary>
    public string? Description { get; set; }

    /// <summary>站点 Logo 的图片附件 ID。</summary>
    public long? LogoId { get; set; }

    /// <summary>站点图标的图片附件 ID。</summary>
    public long? IconId { get; set; }

    /// <summary>主域名的完整基址（如 <c>https://example.com</c>）。用于无请求场景（邮件、后台任务、命令行）、OAuth Issuer，以及后台常规设置关闭多域名模式时的默认地址。</summary>
    public required string PrimaryUrl { get; set; }

    /// <summary>区域性，如 <c>zh-CN</c>。</summary>
    public required string Locale { get; set; }

    /// <summary>IANA 时区，如 <c>Asia/Shanghai</c>。</summary>
    public required string TimeZone { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }

    /// <inheritdoc />
    public int Version { get; set; }
}
