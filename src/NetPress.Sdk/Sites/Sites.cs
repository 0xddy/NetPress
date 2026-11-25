namespace NetPress.Sites;

/// <summary>站点的基本信息（站点设置的快照）。</summary>
/// <param name="Name">站点名。</param>
/// <param name="Description">描述（副标题）；没有为 <see langword="null"/>。</param>
/// <param name="Url">主域名的完整基址，不带尾斜杠（<c>https://example.com</c>）。</param>
/// <param name="Locale">区域性，如 <c>zh-CN</c>。</param>
/// <param name="TimeZone">IANA 时区。</param>
public sealed record SiteInfo(string Name, string? Description, string Url, string Locale, string TimeZone)
{
    private readonly string? _publicUrl;

    /// <summary>安装时生成的站点唯一标识，同一站点的各个节点共享。</summary>
    public Guid Uid { get; init; }

    /// <summary>站点 Logo 的图片附件 ID。</summary>
    public long? LogoId { get; init; }

    /// <summary>站点图标的图片附件 ID。</summary>
    public long? IconId { get; init; }

    /// <summary>当前对外公开基址：开启多域名模式且存在 HTTP 请求时为当前请求域名，否则与主域名 <see cref="Url"/> 相同。</summary>
    public string PublicUrl
    {
        get => string.IsNullOrEmpty(_publicUrl) ? Url : _publicUrl;
        init => _publicUrl = value;
    }

    /// <summary>是否开启多域名模式（跟随当前请求域名）。</summary>
    public bool UrlFromRequest { get; init; }

    /// <summary>把站内路径拼成绝对地址（基于主域名 <see cref="Url"/>）。</summary>
    /// <param name="path">站内路径（<c>/</c> 开头）或绝对 URL（原样返回）。</param>
    /// <returns>绝对地址。</returns>
    public string Absolute(string path) => ResolveAbsolute(Url, path);

    /// <summary>把站内路径拼成公开访问绝对地址（基于 <see cref="PublicUrl"/>）。</summary>
    /// <param name="path">站内路径（<c>/</c> 开头）或绝对 URL（原样返回）。</param>
    /// <returns>绝对地址。</returns>
    public string PublicAbsolute(string path) => ResolveAbsolute(PublicUrl, path);

    /// <summary>返回以 <see cref="PublicUrl"/> 作为 <see cref="Url"/> 的公开输出视图，供前台渲染、SEO、站点地图与 Feed 使用。</summary>
    /// <returns>公开输出的站点信息。</returns>
    public SiteInfo ForPublic() => string.Equals(PublicUrl, Url, StringComparison.Ordinal) ? this : this with { Url = PublicUrl };

    private static string ResolveAbsolute(string origin, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        return origin + (path.StartsWith('/') ? path : "/" + path);
    }
}

/// <summary>读站点信息（每个 Shell 一份；设置改过后由数据层刷新）。插件在钩子里用它拿站点名与基址。</summary>
public interface ISiteInfo
{
    /// <summary>当前快照。</summary>
    SiteInfo Current { get; }
}
