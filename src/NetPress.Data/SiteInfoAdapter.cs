using Microsoft.AspNetCore.Http;
using NetPress.Sites;

namespace NetPress.Data;

/// <summary>把站点快照暴露成 SDK 的 <see cref="ISiteInfo"/>（插件在钩子里拿站点名与基址）。</summary>
internal sealed class SiteInfoAdapter(SiteSnapshotProvider snapshots, IHttpContextAccessor? requests = null) : ISiteInfo
{
    public SiteInfo Current
    {
        get
        {
            var site = snapshots.Current;
            // 管理端可预览名称、Logo 等展示设置，站点身份取自安装记录。
            if (requests?.HttpContext?.Features.Get<SiteInfo>() is { } preview)
                return preview with { Uid = site.Uid };
            return new SiteInfo(site.Name, site.Description, site.PrimaryUrl, site.Locale, site.TimeZone) { Uid = site.Uid, LogoId = site.LogoId, IconId = site.IconId };
        }
    }
}
