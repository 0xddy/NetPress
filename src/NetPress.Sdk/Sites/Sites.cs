namespace NetPress.Sites;

/// <summary>站点的基本信息（站点设置的快照）。</summary>
/// <param name="Name">站点名。</param>
/// <param name="Description">描述（副标题）；没有为 <see langword="null"/>。</param>
/// <param name="Url">主域名的完整基址，不带尾斜杠（<c>https://example.com</c>）。</param>
/// <param name="Locale">区域性，如 <c>zh-CN</c>。</param>
/// <param name="TimeZone">IANA 时区。</param>
public sealed record SiteInfo(string Name, string? Description, string Url, string Locale, string TimeZone)
{
    /// <summary>安装时生成的站点唯一标识，同一站点的各个节点共享。</summary>
    public Guid Uid { get; init; }

    /// <summary>站点 Logo 的图片附件 ID。</summary>
    public long? LogoId { get; init; }

    /// <summary>站点图标的图片附件 ID。</summary>
    public long? IconId { get; init; }

    /// <summary>把站内路径拼成绝对地址。</summary>
    /// <param name="path">站内路径（<c>/</c> 开头）或绝对 URL（原样返回）。</param>
    /// <returns>绝对地址。</returns>
    public string Absolute(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        return Url + (path.StartsWith('/') ? path : "/" + path);
    }
}

/// <summary>读站点信息（每个 Shell 一份；设置改过后由数据层刷新）。插件在钩子里用它拿站点名与基址。</summary>
public interface ISiteInfo
{
    /// <summary>当前快照。</summary>
    SiteInfo Current { get; }
}
