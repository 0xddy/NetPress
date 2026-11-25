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
            var http = requests?.HttpContext;
            var publicUrl = site.UrlFromRequest && http?.Request.Host.HasValue == true && !string.IsNullOrWhiteSpace(http.Request.Scheme)
                ? $"{http.Request.Scheme}://{http.Request.Host.Value}"
                : site.PrimaryUrl;
            // 管理端可预览名称、Logo 等展示设置，站点身份取自安装记录。
            if (http?.Features.Get<SiteInfo>() is { } preview)
            {
                return preview with { Uid = site.Uid, PublicUrl = publicUrl, UrlFromRequest = site.UrlFromRequest };
            }

            return new SiteInfo(site.Name, site.Description, site.PrimaryUrl, site.Locale, site.TimeZone)
            {
                Uid = site.Uid,
                LogoId = site.LogoId,
                IconId = site.IconId,
                PublicUrl = publicUrl,
                UrlFromRequest = site.UrlFromRequest,
            };
        }
    }
}
