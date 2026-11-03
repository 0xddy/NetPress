using NetPress.Sites;

namespace NetPress.Data;

/// <summary>把站点快照暴露成 SDK 的 <see cref="ISiteInfo"/>（插件在钩子里拿站点名与基址）。</summary>
internal sealed class SiteInfoAdapter(SiteSnapshotProvider snapshots) : ISiteInfo
{
    public SiteInfo Current
    {
        get
        {
            var site = snapshots.Current;
            return new SiteInfo(site.Name, site.Description, site.PrimaryUrl, site.Locale, site.TimeZone) { LogoId = site.LogoId, IconId = site.IconId };
        }
    }
}
