using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Kernel;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Shells;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>GET /api/v1/admin/plugins/{id}</c>（挂在 <see cref="AdminEndpoints"/> 的 <c>/admin/plugins</c> 分组下，<c>site:plugins</c>）：
/// 插件详情——列表那一项的字段，加清单全文、依赖关系是否满足（用 SDK 的 <see cref="VersionConstraint"/>）、已安装版本表、可用更新、观察期与熔断信息。
/// 装了多个版本时，清单按站点描述里启用的那个版本给；没启用就取插件目录给出的第一个（开发副本优先，同来源按版本降序，见 <see cref="IPluginCatalog.Find"/>）。
/// </summary>
public static class PluginDetailEndpoints
{
    /// <summary>映射到 <c>/admin/plugins</c> 分组。</summary>
    /// <param name="plugins">分组。</param>
    public static void Map(RouteGroupBuilder plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        plugins.MapGet("/{id}", GetAsync).WithName("GetPluginDetail").WithSummary("插件详情：清单全文、依赖是否满足、已安装版本、可用更新、观察期与熔断信息；不存在 404");  // i18n: ignore
    }

    private static async Task<IResult> GetAsync(
        string id,
        IPluginCatalog catalog,
        IPluginStateStore states,
        IPluginUpdater updater,
        IPluginInstaller installer,
        ShellBuildContext context,
        IStringLocalizer translator, CancellationToken cancellationToken)
    {
        await catalog.RefreshAsync(cancellationToken);
        var candidates = catalog.Find(id);
        if (candidates.Count == 0)
        {
            return Problems.NotFound("PluginDetail.PluginDoesNotExist", id);
        }

        var descriptor = context.Descriptor;
        var enabledRef = descriptor.Plugins.FirstOrDefault(p => p.Id == id);
        var isEnabled = enabledRef.Id is not null;   // PluginRef 是结构体：找不到给 default，按字段判断
        var selected = (isEnabled ? candidates.FirstOrDefault(c => c.Version == enabledRef.Version) : null) ?? candidates[0];
        var manifest = selected.Manifest;

        var all = await states.LoadAsync(cancellationToken);
        var state = all.GetValueOrDefault(id);
        var update = updater.Available.FirstOrDefault(u => u.Id == id);
        var observation = await updater.FindObservationAsync(id, cancellationToken);

        return Results.Ok(new PluginDetailResponse(
            id,
            manifest.Name,
            selected.Version.ToNormalizedString(),
            manifest.Description,
            selected.Origin.ToString().ToLowerInvariant(),
            isEnabled,
            isEnabled ? [.. PluginDependents.Of(catalog, descriptor, id)] : [],
            state?.IsSuspended ?? false,
            state?.SuspendedReason,
            state?.SuspendedAt,
            state?.AutoUpdate ?? false,
            update?.Latest.ToNormalizedString(),
            manifest.Authors,
            manifest.License,
            manifest.Homepage,
            manifest.Category,
            manifest.TextDomain ?? id,
            DescribeHostRequirement(manifest),
            [.. manifest.Dependencies.Select(d => DescribeRelation(catalog, descriptor, d.Key, d.Value, conflict: false))],
            [.. manifest.OptionalDependencies.Select(d => DescribeRelation(catalog, descriptor, d.Key, d.Value, conflict: false))],
            [.. manifest.Conflicts.Select(d => DescribeRelation(catalog, descriptor, d.Key, d.Value, conflict: true))],
            manifest.Exports,
            manifest.Replaces,
            manifest.Permissions,
            [.. candidates.Select(static c => c.Version.ToNormalizedString()).Distinct(StringComparer.Ordinal)],
            [.. installer.Installed().Where(p => p.Id == id).Select(static p => new InstalledPluginResponse(p.Id, p.Version, p.Sha256, p.InstalledAt, p.Source, p.Signer, p.Fingerprint))],
            update is null ? null : DiagnosticsEndpoints.DescribeUpdate(update),
            observation is null ? null : DiagnosticsEndpoints.DescribeObservation(observation),
            state?.PreviousVersion?.ToNormalizedString()));
    }

    /// <summary>对宿主版本的要求（清单 <c>requires.netpress</c>）；没声明为 <see langword="null"/>。</summary>
    private static PluginHostRequirementResponse? DescribeHostRequirement(PluginManifest manifest)
    {
        if (!manifest.Requires.TryGetValue("netpress", out var constraint))
        {
            return null;
        }

        var satisfied = VersionConstraint.TryParse(constraint, out var range) && range is not null && VersionConstraint.Satisfies(range, NetPressVersion.Current);
        return new PluginHostRequirementResponse(constraint, satisfied, NetPressVersion.Current.ToNormalizedString());
    }

    /// <summary>依赖 / 可选依赖 / 冲突的一项。<paramref name="conflict"/> 为真时 <c>Satisfied</c> 表示「没有冲突」；否则表示「已启用且版本满足约束」。</summary>
    private static PluginRelationResponse DescribeRelation(IPluginCatalog catalog, ShellDescriptor descriptor, string id, string constraint, bool conflict)
    {
        var found = catalog.Find(id);
        var enabledRef = descriptor.Plugins.FirstOrDefault(p => p.Id == id);
        var isEnabled = enabledRef.Id is not null;
        var inRange = isEnabled && VersionConstraint.TryParse(constraint, out var range) && range is not null && VersionConstraint.Satisfies(range, enabledRef.Version);
        var satisfied = conflict ? !inRange : inRange;
        return new PluginRelationResponse(id, found.Count > 0 ? found[0].Manifest.Name : null, constraint, found.Count > 0, isEnabled, isEnabled ? enabledRef.Version.ToNormalizedString() : null, satisfied);
    }
}
