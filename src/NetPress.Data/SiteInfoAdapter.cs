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
            // 管理端预览只在此请求内覆盖站点标识。
            if (requests?.HttpContext?.Features.Get<SiteInfo>() is { } preview)
                return preview;
            var site = snapshots.Current;
            return new SiteInfo(site.Name, site.Description, site.PrimaryUrl, site.Locale, site.TimeZone) { LogoId = site.LogoId, IconId = site.IconId };
        }
    }
}
