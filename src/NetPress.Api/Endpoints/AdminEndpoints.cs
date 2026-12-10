using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Audit;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Localization;
using NetPress.Shells;
using NetPress.Themes;
using NetPress.Users;
using NuGet.Versioning;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/admin/plugins</c>（<c>site:plugins</c>）、<c>/themes</c>（<c>site:themes</c>）、<c>/jobs</c>（<c>site:diagnostics</c>）。
/// 启停插件、切主题都是改站点描述并重建 Shell，不重启进程；装包与卸包只动安装目录，装了不等于启用。
/// </summary>
public static class AdminEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var plugins = api.MapGroup("/admin/plugins").WithTags("管理 · 插件").RequireCapability(Capabilities.SitePlugins);  // i18n: ignore
        plugins.MapGet("/", ListPluginsAsync).WithName("ListPlugins");
        PluginDetailEndpoints.Map(plugins);
        plugins.MapGet("/installed", ListInstalledPackages).WithName("ListInstalledPluginPackages").WithSummary("已安装的插件包：来源、哈希、签名者（装了不等于启用）");  // i18n: ignore
        plugins.MapGet("/search", SearchPackagesAsync).WithName("SearchPluginPackages").WithSummary("在配置的插件源里搜索或浏览包：q、source、category、take");  // i18n: ignore
        plugins.MapPost("/install", InstallUploadAsync).WithName("InstallPluginPackage").WithSummary("上传安装（multipart/form-data：file、sha256、force、enable、audit）").DisableAntiforgery().WithPackageUploadLimit().MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/install-from-source", InstallFromSourceAsync).WithName("InstallPluginPackageFromSource").WithSummary("从插件源安装（id、version、source、sha256、force、enable、audit）").MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/install-from-url", InstallFromUrlAsync)
            .WithName("InstallPluginPackageFromUrl")
            .WithSummary("从地址安装（url 为 .nupkg 静态文件的 http / https 地址，sha256、force、enable、audit）：地址不合法 400（code url）；缺省不从本机与内网地址下载（Plugins:AllowPrivatePackageUrls），被拒（private-address）、下载失败（download）、超限、哈希不符与审计不过都是 422，体里带发现")  // i18n: ignore
            .MarkLongOperation();
        plugins.MapDelete("/{id}/package", UninstallPackageAsync).WithName("UninstallPluginPackage").WithSummary("删除已安装的包（version 指定版本，省略为全部版本）；已启用的先停用。deleteData=true 时先让插件自己收拾（卸载回调删自己的表），再删它的文档存储、设置与激活状态").MarkLongOperation();  // i18n: ignore
        plugins.MapGet("/updates", ListUpdates).WithName("ListPluginUpdates").WithSummary("上次检查到的可用更新与更新后的观察期（不查源）");  // i18n: ignore
        plugins.MapPost("/updates/check", CheckUpdatesAsync).WithName("CheckPluginUpdates").WithSummary("对已启用的已安装与随附插件查一遍插件源，返回可用更新").MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/{id}/update", UpdatePluginAsync).WithName("UpdatePlugin").WithSummary("更新到某个版本（查询串或体里的 version，省略为源上最新）：装包 → 切站点描述 → 重建 Shell；不可变部署模式 403，没启用 404，构建失败 422（站点仍在旧版本）").MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/{id}/rollback", RollbackPluginAsync).WithName("RollbackPlugin").WithSummary("回滚到激活状态里记的上一版本（包必须还在）；回滚不触发升级回调").MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/{id}/restore-bundled", RestoreBundledPluginAsync).WithName("RestoreBundledPlugin").WithSummary("恢复随附版本：切换回随附插件并移除覆盖包，保留启用状态与数据").MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/{id}/claim-source", ClaimPluginSourceAsync).WithName("ClaimPluginSource").WithSummary("将历史上传或无源安装的插件包显式认领到命名插件源").MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/{id}/resume", ResumePluginAsync).WithName("ResumePlugin").WithSummary("恢复被熔断暂停的插件：清暂停标记、加回站点描述并重建 Shell；没被熔断 404");  // i18n: ignore
        plugins.MapPut("/{id}/auto-update", SetAutoUpdateAsync).WithName("SetPluginAutoUpdate").WithSummary("开关自动更新（体 enabled）：定时检查到新版本就更新；插件没有激活记录 404");  // i18n: ignore
        plugins.MapPost("/{id}/suspend", SuspendPluginAsync).WithName("SuspendPlugin").WithSummary("手动熔断（体 reason）：从站点描述里拿掉它与依赖它的插件并记下原因；内置模块或没启用 409").MarkLongOperation();  // i18n: ignore
        plugins.MapPost("/{id}/enable", (HttpContext http, string id, ShellChanges changes, IStringLocalizer translator, CancellationToken ct) => TogglePluginAsync(http, id, enable: true, changes, withDependents: false, translator, ct)).WithName("EnablePlugin");
        plugins.MapPost("/{id}/disable", (HttpContext http, string id, ShellChanges changes, IStringLocalizer translator, CancellationToken ct) => TogglePluginAsync(http, id, enable: false, changes, Flag(http, "withDependents"), translator, ct))
            .WithName("DisablePlugin")
            .WithSummary("停用插件（重建 Shell，不重启进程）：还有已启用的插件必需地依赖它时 409，detail 里列出它们、extensions.dependents 是 ID 数组；withDependents=true 则把它们一并停用");  // i18n: ignore

        var themes = api.MapGroup("/admin/themes").WithTags("管理 · 主题").RequireCapability(Capabilities.SiteThemes);  // i18n: ignore
        themes.MapGet("/", ListThemes).WithName("ListThemes").WithSummary("主题列表：origin（bundled 随部署 / installed 装进安装根）、author、deletable、update（上次检查到的新版本）");  // i18n: ignore
        themes.MapPost("/{id}/activate", ActivateThemeAsync)
            .WithName("ActivateTheme")
            .WithSummary("启用主题（重建 Shell）：核对 requires.*，父主题缺失、NetPress 版本不够、必需插件没装或版本不符时 409（extensions.missing），站点描述不动；必需插件装着而没启用的一并启用（autoEnabled；要 site:plugins，没有时 409、码 plugin-inactive）");  // i18n: ignore
        NavigationOverlayEndpoints.Map(themes);
        ThemePackageEndpoints.Map(themes);
        themes.MapDelete("/preview", StopPreview).WithName("StopThemePreview").WithSummary("结束预览：删 cookie，前台回到当前主题");  // i18n: ignore
        themes.MapPost("/{id}/preview", StartPreviewAsync).WithName("StartThemePreview").WithSummary("开始预览：主题能构建就签发 cookie，此后只有自己的前台请求用候选主题渲染；站点不变");  // i18n: ignore
        themes.MapGet("/{id}/files", ListThemeFilesAsync).WithName("ListThemeFiles").WithSummary("某个主题及其父主题、核心兜底里可覆盖的模板文件清单：每项标出所在层与是否已被覆盖");  // i18n: ignore
        themes.MapGet("/{id}/templates", ListTemplatesAsync).WithName("ListTemplateOverrides").WithSummary("某个主题的模板覆盖（五层查找的第一层）");  // i18n: ignore
        themes.MapGet("/{id}/templates/{*path}", GetTemplateAsync).WithName("GetTemplateOverride");
        themes.MapPut("/{id}/templates/{*path}", SaveTemplateAsync).WithName("SaveTemplateOverride").WithSummary("保存模板覆盖：先校验，错误 422，警告随响应返回；改动立即生效");  // i18n: ignore
        themes.MapDelete("/{id}/templates/{*path}", DeleteTemplateAsync).WithName("DeleteTemplateOverride");
        themes.MapGet("/{id}/regions", ListRegionsAsync).WithName("ListRegions");
        themes.MapGet("/{id}/regions/{region}", GetRegionAsync).WithName("GetRegion");
        themes.MapPut("/{id}/regions/{region}", SaveRegionAsync).WithName("SaveRegion").WithSummary("保存区域里的区块（按当前用户的能力清洗）");  // i18n: ignore
        themes.MapDelete("/{id}/regions/{region}", DeleteRegionAsync).WithName("DeleteRegion");
        themes.MapGet("/{id}/options", GetOptionsAsync).WithName("GetThemeOptions").WithSummary("主题选项：清单里的声明、已存的值与叠加默认值之后的有效值");  // i18n: ignore
        themes.MapPut("/{id}/options", SaveOptionsAsync).WithName("SaveThemeOptions").WithSummary("只替换选项值（变体与用户样式不动）：按声明校验，不合法 422");  // i18n: ignore
        themes.MapGet("/{id}/variations", ListVariationsAsync).WithName("ListThemeVariations").WithSummary("可选的风格变体（含父主题的），标出当前选中的那个");  // i18n: ignore
        themes.MapGet("/active/block-styles", async (IBlockGlobalStyles styles, CancellationToken ct) => Results.Ok(await styles.GetAsync(ct))).WithName("GetBlockGlobalStyles");
        themes.MapPatch("/active/block-styles", ApplyBlockStylesAsync).WithName("ApplyBlockGlobalStyles");
        themes.MapGet("/active/separator-styles", async (ISeparatorGlobalStyles styles, CancellationToken ct) => Results.Ok(await styles.GetAsync(ct))).WithName("GetSeparatorGlobalStyles");
        themes.MapPatch("/active/separator-styles", ApplySeparatorStylesAsync).WithName("ApplySeparatorGlobalStyles");
        themes.MapGet("/{id}/settings", GetSettingsAsync).WithName("GetThemeSettings").WithSummary("某个主题存的整套设置：变体、选项值、用户全局样式");  // i18n: ignore
        themes.MapPut("/{id}/settings", SaveSettingsAsync).WithName("SaveThemeSettings").WithSummary("整体替换整套设置，没给的属性按清空算；不合法 422");  // i18n: ignore
        themes.MapDelete("/{id}/settings", DeleteSettingsAsync).WithName("DeleteThemeSettings").WithSummary("清空某个主题存的设置，回到主题默认");  // i18n: ignore

        var jobs = api.MapGroup("/admin/jobs").WithTags("管理 · 任务");  // i18n: ignore
        jobs.MapGet("/", ListJobsAsync).RequireCapability(Capabilities.SiteDiagnostics).WithName("ListJobs").WithSummary("任务队列：status、type、page、pageSize");  // i18n: ignore
        jobs.MapGet("/{id:long}", GetJobAsync).RequireCapability(Capabilities.SiteDiagnostics).WithName("GetJob");
        jobs.MapPost("/", EnqueueAsync).RequireCapability(Capabilities.SiteJobs).WithName("EnqueueJob").WithSummary("入队（type、payload、runAt、uniqueKey）");  // i18n: ignore
        jobs.MapPost("/run", RunAsync).RequireCapability(Capabilities.SiteJobs).WithName("RunJobs").WithSummary("手动跑一轮：入队到点的周期任务并执行").MarkLongOperation();  // i18n: ignore
        jobs.MapPost("/{id:long}/retry", RetryAsync).RequireCapability(Capabilities.SiteJobs).WithName("RetryJob");
        jobs.MapDelete("/{id:long}", DeleteJobAsync).RequireCapability(Capabilities.SiteJobs).WithName("DeleteJob");
    }

    private static async Task<IResult> ListPluginsAsync(IPluginCatalog catalog, IPluginStateStore states, IPluginUpdater updater, ShellChanges changes, CancellationToken cancellationToken)
    {
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = await changes.EffectiveDescriptorAsync(cancellationToken);
        var enabledEntries = new HashSet<PluginDescriptor>();
        foreach (var plugin in descriptor.Plugins)
        {
            var candidates = catalog.Find(plugin.Id);
            if (candidates.Count > 0)
            {
                enabledEntries.Add(candidates.FirstOrDefault(p => p.Version == plugin.Version) ?? candidates[0]);
            }
        }
        var all = await states.LoadAsync(cancellationToken);
        var updates = updater.Available.ToDictionary(static u => u.Id, static u => u.Latest.ToNormalizedString(), StringComparer.Ordinal);
        var list = catalog.Plugins
            .OrderBy(static p => p.Id, StringComparer.Ordinal)
            .Select(p =>
            {
                var state = all.GetValueOrDefault(p.Id);
                var isEnabled = enabledEntries.Contains(p);
                return new PluginResponse(
                    p.Id,
                    p.Manifest.Name,
                    p.Version.ToString(),
                    p.Manifest.Description,
                    p.Origin.ToString().ToLowerInvariant(),
                    isEnabled,
                    isEnabled ? [.. PluginDependents.Of(catalog, descriptor, p.Id)] : [],
                    state?.IsSuspended ?? false,
                    state?.SuspendedReason,
                    state?.AutoUpdate ?? false,
                    updates.GetValueOrDefault(p.Id));
            })
            .ToList();
        return Results.Ok(new PluginsResponse(descriptor.Version, list, [.. catalog.Problems.Select(static p => new PluginProblemResponse(p.Path, p.Message))]));
    }

    private static IResult ListUpdates(IPluginUpdater updater) => Results.Ok(Describe(updater));

    private static async Task<IResult> CheckUpdatesAsync(IPluginUpdater updater, CancellationToken cancellationToken)
    {
        _ = await updater.CheckAsync(cancellationToken);
        return Results.Ok(Describe(updater));
    }

    private static async Task<IResult> UpdatePluginAsync(HttpContext http, string id, IPluginUpdater updater, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var version = await ReadVersionAsync(http, cancellationToken);
        if (version is { Length: > 0 } && !SemanticVersion.TryParse(version, out _))
        {
            return Problems.BadRequest("Admin.VersionIsNotAValidSemanticVersion", version);
        }

        return Switched(id, await updater.UpdateAsync(id, version, cancellationToken), I18n.Mark("Admin.CannotUpdate"), translator);
    }

    private static async Task<IResult> RollbackPluginAsync(string id, IPluginUpdater updater, IStringLocalizer translator, CancellationToken cancellationToken) =>
        Switched(id, await updater.RollbackAsync(id, cancellationToken), I18n.Mark("Admin.CannotRollBack"), translator);

    private static async Task<IResult> RestoreBundledPluginAsync(string id, IPluginUpdater updater, IStringLocalizer translator, CancellationToken cancellationToken) =>
        Switched(id, await updater.RestoreBundledAsync(id, cancellationToken), I18n.Mark("Admin.CannotRestoreBundled"), translator);

    private static async Task<IResult> ClaimPluginSourceAsync(string id, PluginClaimSourceRequest body, IPluginInstaller installer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Source))
        {
            return Problems.BadRequest("Admin.ThePluginSourceNameIsRequired");
        }

        var result = await installer.ClaimSourceAsync(id, body.Source, cancellationToken);
        if (result.Succeeded)
        {
            return Results.Ok(new PluginSwitchResponse(id, null, null, result.Source));
        }

        var message = result.Message ?? translator["Admin.CannotClaimSource"].Value;
        return result.Code switch
        {
            "immutable" => Problems.Detail(StatusCodes.Status403Forbidden, "AdminNotice.ImmutableDeploymentMode", message),
            "not-installed" or "source-not-found" or "not-found" => Problems.NotFoundDetail(message),
            "source-unavailable" => Problems.Detail(StatusCodes.Status503ServiceUnavailable, "Admin.CannotClaimSource", message),
            _ => Problems.Detail(StatusCodes.Status422UnprocessableEntity, "Admin.CannotClaimSource", message),
        };
    }

    private static async Task<IResult> ResumePluginAsync(HttpContext http, string id, PluginCircuitBreaker breaker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var result = await breaker.ResumeAsync(id, cancellationToken);
        if (result.Succeeded)
        {
            if (result.Message is not null)
            {
                LongOperationHeaders.MarkNormal(http.Response);
            }
            else
            {
                LongOperationHeaders.Mark(http.Response);
            }
        }

        return Switched(id, result, I18n.Mark("Admin.CannotRestore"), translator);
    }

    private static async Task<IResult> SetAutoUpdateAsync(string id, PluginAutoUpdateRequest body, IPluginUpdater updater, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        return await updater.SetAutoUpdateAsync(id, body.Enabled, cancellationToken)
            ? Results.Ok(new PluginSwitchResponse(id, null, null, body.Enabled ? translator["Admin.AutoUpdatesEnabled"] : translator["Admin.AutoUpdatesDisabled"]))
            : Problems.NotFound("Admin.PluginHasNoActivationRecordThereIsNoneUntilIt", id);
    }

    private static async Task<IResult> SuspendPluginAsync(string id, PluginSuspendRequest body, PluginCircuitBreaker breaker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(body.Reason) ? translator["Admin.ManuallyDeactivatedAndFlaggedByAnAdministrator"] : body.Reason;
        var result = await breaker.SuspendAsync(id, reason, cancellationToken);
        return Switched(id, result.Succeeded ? result with { Message = result.Message is null ? reason : translator["Admin.Label", reason, result.Message] } : result, I18n.Mark("Admin.CannotTripTheBreaker"), translator);
    }

    private static PluginUpdatesResponse Describe(IPluginUpdater updater) => new(
        [.. updater.Available.Select(DiagnosticsEndpoints.DescribeUpdate)],
        [.. updater.Observations.Select(DiagnosticsEndpoints.DescribeObservation)])
    {
        Incompatible = updater.Incompatible.Count > 0
            ? [.. updater.Incompatible.Select(static u => new PluginIncompatibleUpdateResponse(u.Id, u.Current.ToNormalizedString(), u.Latest.ToNormalizedString(), u.RequiredNetPress, u.Source, u.CheckedAt))]
            : null,
        LastCheckedAt = updater.LastCheckedAt,
    };

    /// <summary>目标版本：查询串 <c>?version=</c> 优先，其次 JSON 体里的 <c>version</c>；都没有为 <see langword="null"/>（取源上最新）。</summary>
    private static async Task<string?> ReadVersionAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (ContentEndpoints.Value(http.Request.Query["version"]) is { } query)
        {
            return query;
        }

        if (http.Request.ContentLength is > 0 && http.Request.HasJsonContentType())
        {
            var body = await http.Request.ReadFromJsonAsync<PluginUpdateRequest>(cancellationToken);
            return body?.Version;
        }

        return null;
    }

    /// <summary>更新 / 回滚 / 恢复的结果 → HTTP：不可变部署模式 403，没启用 / 没被熔断 / 没安装 404，其余失败 422。</summary>
    private static IResult Switched(string id, PluginUpdateResult result, string title, IStringLocalizer translator)
    {
        if (result.Succeeded)
        {
            return Results.Ok(new PluginSwitchResponse(id, result.From?.ToNormalizedString(), result.To?.ToNormalizedString(), result.Message));
        }

        var message = result.Message ?? $"{translator[title]} {id}";
        return result.Code switch
        {
            "immutable" => Problems.Detail(StatusCodes.Status403Forbidden, "AdminNotice.ImmutableDeploymentMode", message),
            "not-enabled" or "not-suspended" or "not-installed" or "no-bundled" => Problems.NotFoundDetail(message),
            "built-in" or "auto-suspend-disabled" or "same-version" or "not-overridden" => Problems.ConflictDetail(message),
            "source-unavailable" => Problems.Detail(StatusCodes.Status503ServiceUnavailable, title, message),
            _ => Problems.Detail(StatusCodes.Status422UnprocessableEntity, title, message),
        };
    }

    private static async Task<IResult> TogglePluginAsync(HttpContext? http, string id, bool enable, ShellChanges changes, bool withDependents, IStringLocalizer translator, CancellationToken cancellationToken) =>
        ToResult(http, enable ? await changes.EnablePluginAsync(id, cancellationToken) : await changes.DisablePluginAsync(id, withDependents, cancellationToken), translator);

    /// <summary>
    /// Shell 变更的结果 → HTTP：生效 200（描述；切主题时一并启用的插件在 autoEnabled），没安装 404，依赖挡住 409（extensions.dependents），
    /// 当前主题链要这个插件 409（extensions.requiredByTheme，要先换主题，withDependents 也没用），主题要求没满足 409（extensions.missing），
    /// 构建失败 422（step / pluginId），保存冲突 409。
    /// </summary>
    private static IResult ToResult(HttpContext? http, ShellChangeResult result, IStringLocalizer translator)
    {
        if (http is not null)
        {
            if (result.Kind == ShellChangeKind.Applied)
            {
                LongOperationHeaders.Mark(http.Response);
            }
            else if (result.Kind == ShellChangeKind.Unchanged)
            {
                LongOperationHeaders.MarkNormal(http.Response);
            }
        }

        return result.Kind switch
        {
            ShellChangeKind.Applied or ShellChangeKind.Unchanged => Results.Ok(Describe(result)),
            ShellChangeKind.NotFound => Problems.NotFoundDetail(result.Message ?? translator["Errors.NotFound"]),
            ShellChangeKind.Blocked when result.RequiredByTheme is { } theme => Problems.Detail(StatusCodes.Status409Conflict, "Errors.Conflict", result.Message, extensions: new Dictionary<string, object?> { ["dependents"] = result.Dependents?.ToArray() ?? [], ["requiredByTheme"] = theme }),
            ShellChangeKind.Unmet => Problems.Detail(StatusCodes.Status409Conflict, "Admin.TheThemeSRequirementsAreNotMetTheSiteDescription", result.Message, extensions: new Dictionary<string, object?> { ["missing"] = result.Missing.Select(ThemePackageEndpoints.DescribeRequirement).ToArray() }),
            ShellChangeKind.Blocked => Problems.Problem(StatusCodes.Status409Conflict, "Errors.Conflict", "Admin.AddWithDependentsTrueToDeactivateThemToo", arguments: [result.Message ?? string.Empty], extensions: new Dictionary<string, object?> { ["dependents"] = result.Dependents?.ToArray() ?? [] }),
            ShellChangeKind.BuildFailed => Problems.Detail(StatusCodes.Status422UnprocessableEntity, "Admin.ShellBuildFailedTheSiteDescriptionWasNotChanged", result.Message, extensions: new Dictionary<string, object?> { ["step"] = result.Step, ["pluginId"] = result.PluginId }),
            _ => Problems.ConflictDetail(result.Message ?? translator["Admin.TheSiteDescriptionWasJustChanged"]),
        };
    }

    /// <summary>查询串里的开关：<c>?name=true</c>（大小写不限）为真。</summary>
    private static bool Flag(HttpContext http, string name) =>
        string.Equals(ContentEndpoints.Value(http.Request.Query[name]), "true", StringComparison.OrdinalIgnoreCase);

    private static IResult ListInstalledPackages(IPluginInstaller installer) =>
        Results.Ok(installer.Installed().Select(static p => new InstalledPluginResponse(p.Id, p.Version, p.Sha256, p.InstalledAt, p.Source, p.Signer, p.Fingerprint)).ToArray());

    private static async Task<IResult> SearchPackagesAsync(HttpContext http, IPluginInstaller installer, CancellationToken cancellationToken)
    {
        var query = ContentEndpoints.Value(http.Request.Query["q"]) ?? "";
        var source = ContentEndpoints.Value(http.Request.Query["source"]);
        var category = ContentEndpoints.Value(http.Request.Query["category"]);
        var take = Math.Clamp(Paging.ReadInt(http.Request.Query["take"], 20), 1, 100);
        var packages = await installer.SearchAsync(query, take, source, category, cancellationToken);
        return Results.Ok(packages.Select(static p => new PluginPackageResponse(p.Id, p.Version, p.Title, p.Description, p.Authors, p.Source)
        {
            Category = p.Category,
            Tags = p.Tags.Count > 0 ? p.Tags : null,
            IconUrl = p.IconUrl,
            Homepage = p.Homepage,
            License = p.License,
            Verified = p.Verified,
            Featured = p.Featured,
            RequiresNetPress = p.RequiresNetPress,
            HostCompatible = p.Kind is not null ? p.HostCompatible : null,
            Sha256 = p.Sha256,
            Size = p.Size,
            PublishedAt = p.PublishedAt,
        }).ToArray());
    }

    /// <summary>上传一个 nupkg 安装：审计不过 422（体里带发现），不可变部署模式 403。<paramref name="enable"/> 为真时顺带写进站点描述并重建 Shell。</summary>
    /// <param name="http">当前请求（审计日志的动作人）。</param>
    /// <param name="file">nupkg。</param>
    /// <param name="sha256">期望的包哈希。</param>
    /// <param name="force">越过审计里的错误。</param>
    /// <param name="enable">装完顺带启用。</param>
    /// <param name="audit">查漏洞库（缺省查）。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="changes">Shell 变更（装完启用时重建）。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallUploadAsync(
        HttpContext http,
        IFormFile file,
        [FromForm] string? sha256,
        [FromForm] bool? force,
        [FromForm] bool? enable,
        [FromForm] bool? audit,
        IPluginInstaller installer,
        ShellChanges changes,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var options = new PluginInstallOptions { ExpectedSha256 = sha256, Force = force ?? false, Audit = audit ?? true };
        PluginInstallResult result;
        await using (var stream = file.OpenReadStream())
        {
            result = await installer.InstallAsync(stream, options, cancellationToken);
        }

        return await CompleteInstallAsync(http, result, enable ?? false, changes, translator, cancellationToken);
    }

    /// <summary>从配置的插件源按 ID 安装；源里没有这个包 404。</summary>
    /// <param name="http">当前请求（审计日志的动作人）。</param>
    /// <param name="body">包 ID 与选项。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="changes">Shell 变更（装完启用时重建）。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallFromSourceAsync(
        HttpContext http,
        PluginSourceInstallRequest body,
        IPluginInstaller installer,
        ShellChanges changes,
        IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return Problems.BadRequest("Admin.ThePackageIDIsRequired");
        }

        var options = new PluginInstallOptions { ExpectedSha256 = body.Sha256, Force = body.Force, Audit = body.Audit, Source = body.Source };
        var result = await installer.InstallAsync(body.Id, body.Version, options, cancellationToken);
        return await CompleteInstallAsync(http, result, body.Enable, changes, translator, cancellationToken);
    }

    /// <summary>从地址安装（地址指向一个 .nupkg 静态文件）；地址不合法 400（<c>code</c> 为 <c>url</c>），其余同按 ID 安装。</summary>
    /// <param name="http">当前请求（审计日志的动作人）。</param>
    /// <param name="body">地址与选项。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="changes">Shell 变更（装完启用时重建）。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallFromUrlAsync(
        HttpContext http,
        PluginUrlInstallRequest body,
        IPluginInstaller installer,
        ShellChanges changes,
        IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!Problems.TryPackageUrl(body.Url, out var url))
        {
            return Problems.InvalidPackageUrl("Admin.UrlMustBeAFullAddressStartingWithHttpOr");
        }

        var options = new PluginInstallOptions { ExpectedSha256 = body.Sha256, Force = body.Force, Audit = body.Audit };
        var result = await installer.InstallFromUrlAsync(url, options, cancellationToken);
        if (result.Findings.FirstOrDefault(static f => f.Code == "url") is { } invalid)
        {
            return Problems.InvalidPackageUrlDetail(invalid.Message);
        }

        return await CompleteInstallAsync(http, result, body.Enable, changes, translator, cancellationToken);
    }

    private static async Task<IResult> UninstallPackageAsync(HttpContext http, string id, IPluginInstaller installer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!NetPress.Plugins.PluginId.IsValid(id))
        {
            return Problems.Detail(StatusCodes.Status400BadRequest, "Admin.CannotUninstall", translator["Admin.FailedToUninstallPluginPackage", id].Value);
        }

        SemanticVersion? version = null;
        if (ContentEndpoints.Value(http.Request.Query["version"]) is { } raw && !SemanticVersion.TryParse(raw, out version))
        {
            return Problems.BadRequest("Admin.VersionIsNotAValidSemanticVersion", raw);
        }

        var deleteData = Flag(http, "deleteData");
        var result = await installer.UninstallAsync(id, version, deleteData, cancellationToken);
        if (result.Succeeded)
        {
            var which = version?.ToNormalizedString();
            await PackageAudit.WriteAsync(http, new AuditEntryDraft
            {
                Action = AuditActions.Uninstall,
                ObjectType = AuditObjectTypes.Plugin,
                ObjectId = id,
                ObjectTitle = id,
                Summary = translator["Admin.DeletedPluginPackage", id, which ?? translator["Admin.AllVersions"], deleteData ? translator["Admin.DataDeleted"] : ""],
                Details = PackageAudit.Details(("version", which), ("deleteData", deleteData ? "true" : null)),
            });
            return Results.NoContent();
        }

        var message = result.Message ?? translator["Admin.FailedToUninstallPluginPackage", id];
        return result.Code switch
        {
            "immutable" => Problems.Detail(StatusCodes.Status403Forbidden, "AdminNotice.ImmutableDeploymentMode", message, code: result.Code),
            "enabled" or "other-versions-installed" => Problems.Detail(StatusCodes.Status409Conflict, "Errors.Conflict", message, code: result.Code),
            "not-installed" => Problems.Detail(StatusCodes.Status404NotFound, "Errors.NotFound", message, code: result.Code),
            "not-ready" => Problems.Detail(StatusCodes.Status503ServiceUnavailable, "Admin.CannotUninstall", message, code: result.Code),
            "cleanup-failed" or "package-store" or "package-delete-failed" => Problems.Detail(StatusCodes.Status500InternalServerError, "Admin.CannotUninstall", message, code: result.Code),
            _ => Problems.Detail(StatusCodes.Status422UnprocessableEntity, "Admin.CannotUninstall", message, code: result.Code),
        };
    }

    /// <summary>安装结果 → HTTP：不可变部署模式 403、源里没有 404、其余失败 422（体里带发现），成功 200（可顺带启用；装上了就记审计日志）。</summary>
    private static async Task<IResult> CompleteInstallAsync(HttpContext http, PluginInstallResult result, bool enable, ShellChanges changes, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var response = DescribeInstall(result);
        if (result.Succeeded && result.Id is { } installedId)
        {
            var version = result.Version?.ToNormalizedString() ?? string.Empty;
            await PackageAudit.WriteAsync(http, new AuditEntryDraft
            {
                Action = AuditActions.Install,
                ObjectType = AuditObjectTypes.Plugin,
                ObjectId = installedId,
                ObjectTitle = installedId,
                Summary = translator["Admin.InstalledPluginPackage", installedId, version, result.Replaced ? translator["Admin.OverwroteInstalledPlugin"] : ""],
                Details = PackageAudit.Details(("version", version), ("sha256", result.Sha256), ("replaced", result.Replaced ? "true" : null)),
            });
        }

        if (!result.Succeeded)
        {
            if (result.Findings.FirstOrDefault(static f => string.Equals(f.Code, "runtime-install-disabled", StringComparison.Ordinal)) is { } disabled)
            {
                return Problems.Detail(StatusCodes.Status403Forbidden, "AdminNotice.ImmutableDeploymentMode", disabled.Message);
            }

            if (result.Findings.FirstOrDefault(static f => f.Code is "not-found" or "source") is { } missing)
            {
                return Problems.NotFoundDetail(missing.Message);
            }

            return Results.Json(response, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        if (result.Switched?.Descriptor is { } switched)
        {
            return Results.Ok(response with { Descriptor = Describe(switched) });
        }

        if (!enable)
        {
            return Results.Ok(response);
        }

        var toggled = await TogglePluginAsync(http: null, result.Id!, enable: true, changes, withDependents: false, translator, cancellationToken);
        if (toggled is IValueHttpResult<DescriptorResponse> { Value: { } descriptor })
        {
            return Results.Ok(response with { Descriptor = descriptor });
        }

        // 包已落盘，只是没能带着它重建 Shell：状态码与 step / pluginId 照 ApplyAsync 的来，detail 说清包已装好
        return Problems.WithDetail(toggled, "Admin.PluginPackageWasInstalledButActivatingItFailed", result.Id!, result.Version?.ToNormalizedString() ?? string.Empty);
    }

    private static PluginInstallResponse DescribeInstall(PluginInstallResult result) => new(
        result.Succeeded,
        result.Id,
        result.Version?.ToNormalizedString(),
        result.Sha256,
        result.Signature is { } signature ? new PluginSignatureResponse(signature.Subject, signature.Fingerprint, signature.Timestamp, signature.Trusted, signature.ChainValid) : null,
        [.. result.Findings.Select(static f => new PluginFindingResponse(f.Severity.ToString().ToLowerInvariant(), f.Code, f.Message))],
        result.Replaced,
        null);

    /// <summary>
    /// 主题列表。来源看安装器：在 <see cref="IThemeInstaller.Installed"/> 里的是装进安装根的，其余随部署（Api 引用不到主题子系统的目录）；
    /// 能删 = 装进安装根、能在运行时装删、不是当前主题也不是它的父主题（同 WordPress 不给当前主题和父主题删除链接）。
    /// </summary>
    private static IResult ListThemes(IThemeCatalog themes, IThemeScreenshots screenshots, IThemeInstaller installer, ShellBuildContext context)
    {
        var installed = installer.Installed().Select(static i => i.Id).ToHashSet(StringComparer.Ordinal);
        var chain = ThemeChains.Resolve(themes, context.Descriptor.Theme).Select(static t => t.Id).ToHashSet(StringComparer.Ordinal);
        var updates = installer.Available.ToDictionary(static u => u.Id, static u => u.Latest.ToNormalizedString(), StringComparer.Ordinal);
        return Results.Ok(themes.List().Select(t => new ThemeResponse(
            t.Id,
            t.Name,
            t.Version,
            t.Description,
            t.Parent,
            t.Id == context.Descriptor.Theme,
            t.Assembly,
            screenshots.Url(t.Id),
            installed.Contains(t.Id) ? "installed" : "bundled",
            t.Author,
            installer.CanInstall && installed.Contains(t.Id) && !chain.Contains(t.Id),
            updates.GetValueOrDefault(t.Id))).ToArray());
    }

    /// <summary>开始预览：主题不存在 404，构建失败（或不是登录用户）422。预览当前主题也允许，只是看不出区别。</summary>
    /// <param name="http">当前请求（cookie 写在它的响应上）。</param>
    /// <param name="id">候选主题。</param>
    /// <param name="preview">预览服务。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主题、过期时间与前台地址。</returns>
    private static async Task<IResult> StartPreviewAsync(HttpContext http, string id, IThemePreview preview, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        try
        {
            var expiresAt = await preview.StartAsync(http, id, cancellationToken);
            if (http.Items.TryGetValue(ShellHost.PreviewBuiltOrAwaitedItemKey, out var flag) && flag is false)
            {
                LongOperationHeaders.MarkNormal(http.Response);
            }
            else
            {
                LongOperationHeaders.Mark(http.Response);
            }

            return Results.Ok(new ThemePreviewResponse(id, expiresAt, "/"));
        }
        catch (KeyNotFoundException ex)
        {
            return Problems.NotFoundDetail(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Problems.Detail(StatusCodes.Status422UnprocessableEntity, "Admin.CannotPreview", ex.Message);
        }
    }

    /// <summary>结束预览：删 cookie；没在预览也是 204。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="preview">预览服务。</param>
    /// <returns>204。</returns>
    private static IResult StopPreview(HttpContext http, IThemePreview preview)
    {
        preview.Stop(http);
        return Results.NoContent();
    }

    /// <summary>启用主题；随主题一并启用插件要 <c>site:plugins</c>（没有时装着没启用的必需插件也算没满足，409 的 <c>missing</c> 里码是 <c>plugin-inactive</c>）。</summary>
    private static async Task<IResult> ActivateThemeAsync(HttpContext http, string id, ShellChanges changes, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken) =>
        ToResult(http, await changes.ActivateThemeAsync(id, await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken), cancellationToken), translator);

    private static async Task<IResult> ListThemeFilesAsync(string id, IThemeCatalog themes, IThemeFileCatalog files, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        return Results.Ok((await files.ListAsync(id, cancellationToken)).Select(static f => new ThemeFileResponse(f.Path, f.Layer.ToString().ToLowerInvariant(), f.Overridden)).ToArray());
    }

    private static async Task<IResult> ListTemplatesAsync(string id, IThemeCatalog themes, ITemplateOverrideStore overrides, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        return Results.Ok((await overrides.ListAsync(id, cancellationToken)).Select(o => new TemplateOverrideResponse(o.ThemeId, o.Path, o.Content, o.UpdatedAt, o.Version, null)).ToArray());
    }

    private static async Task<IResult> GetTemplateAsync(string id, string path, ITemplateOverrideStore overrides, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var item = await overrides.GetAsync(id, path, cancellationToken);
        return item is null ? Problems.NotFound("Admin.ThemeHasNoOverrideFor", id, path) : Results.Ok(new TemplateOverrideResponse(item.ThemeId, item.Path, item.Content, item.UpdatedAt, item.Version, null));
    }

    private static async Task<IResult> SaveTemplateAsync(string id, string path, TemplateWriteRequest body, IThemeCatalog themes, ITemplateOverrideStore overrides, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        var result = await overrides.SaveAsync(id, path, body.Content, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var saved = result.Override!;
        return Results.Ok(new TemplateOverrideResponse(saved.ThemeId, saved.Path, saved.Content, saved.UpdatedAt, saved.Version, result.Warnings.Count > 0 ? result.Warnings : null));
    }

    private static async Task<IResult> DeleteTemplateAsync(string id, string path, ITemplateOverrideStore overrides, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await overrides.DeleteAsync(id, path, cancellationToken) ? Results.NoContent() : Problems.NotFound("Admin.ThemeHasNoOverrideFor", id, path);

    private static async Task<IResult> ListRegionsAsync(string id, IThemeCatalog themes, IRegionStore regions, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        return Results.Ok((await regions.ListAsync(id, cancellationToken)).Select(static r => new RegionResponse(r.ThemeId, r.Region, r.Body, r.UpdatedAt, r.Version)).ToArray());
    }

    private static async Task<IResult> GetRegionAsync(string id, string region, IRegionStore regions, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var item = await regions.GetAsync(id, region, cancellationToken);
        return item is null ? Problems.NotFound("Admin.AreaOfThemeHasNoContent", id, region) : Results.Ok(new RegionResponse(item.ThemeId, item.Region, item.Body, item.UpdatedAt, item.Version));
    }

    private static async Task<IResult> SaveRegionAsync(string id, string region, RegionWriteRequest body, IThemeCatalog themes, IRegionStore regions, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var manifest = themes.Find(id);
        if (manifest is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        // 区域可以是父主题声明的（子主题继承）
        var declared = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var level = manifest; level is not null && visited.Add(level.Id); level = level.Parent is { } parent ? themes.Find(parent) : null)
        {
            declared.AddRange(level.Regions.Keys);
        }

        if (!declared.Contains(region, StringComparer.Ordinal))
        {
            return Problems.BadRequest("Admin.ThemeDoesNotDeclareAreaAvailable", id, region, string.Join(", ", declared.Distinct(StringComparer.Ordinal)));
        }

        var tree = body.Body ?? (body.Text is { } text ? Blocks.BlockTree.FromText(text) : null);
        if (tree is null)
        {
            return Problems.BadRequest("Admin.ProvideBodyABlockTreeOrText");
        }

        var saved = await regions.SaveAsync(id, region, tree, cancellationToken);
        return Results.Ok(new RegionResponse(saved.ThemeId, saved.Region, saved.Body, saved.UpdatedAt, saved.Version));
    }

    private static async Task<IResult> DeleteRegionAsync(string id, string region, IRegionStore regions, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await regions.DeleteAsync(id, region, cancellationToken) ? Results.NoContent() : Problems.NotFound("Admin.AreaOfThemeHasNoContent", id, region);

    private static async Task<IResult> GetOptionsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        var translator = factory.Create(id, string.Empty);
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        return Results.Ok(DescribeOptions(settings.Declarations(id), await settings.GetAsync(id, cancellationToken), translator));
    }

    private static async Task<IResult> SaveOptionsAsync(string id, ThemeOptionsWriteRequest body, IThemeCatalog themes, IThemeSettingsStore settings, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        var translator = factory.Create(id, string.Empty);
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        var current = await settings.GetAsync(id, cancellationToken);
        var result = await settings.SaveAsync(id, current with { Options = body.Values }, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.Ok(DescribeOptions(settings.Declarations(id), result.Settings!, translator));
    }

    private static async Task<IResult> ListVariationsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        var translator = factory.Create(id, string.Empty);
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        var active = (await settings.GetAsync(id, cancellationToken)).Variation;
        return Results.Ok(settings.Variations(id).Select(v => new ThemeVariationResponse(v.Id, ApiText.Translate(translator, v.Title), string.Equals(v.Id, active, StringComparison.Ordinal))).ToArray());
    }

    private static async Task<IResult> ApplyBlockStylesAsync(BlockGlobalStylesWriteRequest body, IBlockGlobalStyles styles, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Theme) || body.Changes is null || body.Version is null)
            return Results.BadRequest();
        try
        {
            var result = await styles.ApplyAsync(body.Theme, body.Version.Value, body.Changes, ct);
            return result is null ? Results.Conflict() : Results.Ok(result);
        }
        catch (ArgumentException)
        {
            return Results.UnprocessableEntity();
        }
    }

    private static async Task<IResult> ApplySeparatorStylesAsync(SeparatorStylesWriteRequest body, ISeparatorGlobalStyles styles, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Theme) || body.Changes is null || body.Version is null)
            return Results.BadRequest();
        try
        {
            var result = await styles.ApplyAsync(body.Theme, body.Version.Value, body.Changes, ct);
            return result is null ? Results.Conflict() : Results.Ok(result);
        }
        catch (ArgumentException)
        {
            return Results.UnprocessableEntity();
        }
    }

    private static async Task<IResult> GetSettingsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        return Results.Ok(DescribeSettings(await settings.GetAsync(id, cancellationToken)));
    }

    private static async Task<IResult> SaveSettingsAsync(string id, ThemeSettingsWriteRequest body, IThemeCatalog themes, IThemeSettingsStore settings, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        var next = new ThemeSettings { Variation = body.Variation, Options = body.Options, Styles = body.Styles };
        var result = await settings.SaveAsync(id, next, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.Ok(DescribeSettings(result.Settings!));
    }

    private static async Task<IResult> DeleteSettingsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound("Admin.ThemeDoesNotExist", id);
        }

        var result = await settings.SaveAsync(id, ThemeSettings.Empty, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.NoContent();
    }

    private static ThemeSettingsResponse DescribeSettings(ThemeSettings settings) => new(settings.Variation, settings.Options, settings.Styles);

    private static ThemeOptionsResponse DescribeOptions(IReadOnlyList<ThemeOptionDeclaration> declarations, ThemeSettings settings, IStringLocalizer translator)
    {
        var values = new JsonObject();
        var effective = new JsonObject();
        foreach (var declaration in declarations)
        {
            effective[declaration.Name] = declaration.Default is { } fallback ? ToNode(fallback) : null;
        }

        if (settings.Options is { ValueKind: JsonValueKind.Object } stored)
        {
            foreach (var property in stored.EnumerateObject())
            {
                values[property.Name] = ToNode(property.Value);
                effective[property.Name] = ToNode(property.Value);
            }
        }

        return new ThemeOptionsResponse([.. declarations.Select(declaration => DescribeDeclaration(declaration, translator))], values, effective);
    }

    private static ThemeOptionDeclarationResponse DescribeDeclaration(ThemeOptionDeclaration declaration, IStringLocalizer translator) =>
        new(declaration.Name, declaration.Type, ApiText.Translate(translator, declaration.Label), declaration.Group is { } group ? ApiText.Translate(translator, group) : null, declaration.Description is { } description ? ApiText.Translate(translator, description) : null, declaration.Default, declaration.Options, [.. declaration.Item.Select(item => DescribeDeclaration(item, translator))]);

    private static JsonNode? ToNode(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => JsonObject.Create(element),
        JsonValueKind.Array => JsonArray.Create(element),
        _ => JsonValue.Create(element),
    };

    private static DescriptorResponse Describe(ShellDescriptor descriptor) => new(descriptor.Version, descriptor.Theme, [.. descriptor.Plugins.Select(static p => p.Id)]);

    /// <summary>生效的变更 → 描述；切主题时一并启用了插件的，带上它们与说明。</summary>
    private static DescriptorResponse Describe(ShellChangeResult result) => Describe(result.Descriptor!) with
    {
        AutoEnabled = result.AutoEnabled.Count > 0 ? [.. result.AutoEnabled.Select(static p => p.Id)] : null,
        Message = result.Message,
    };

    private static async Task<IResult> ListJobsAsync(HttpContext http, IJobQueue queue, ApiOptions options, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, JobQuery.DefaultPageSize, options.MaxPageSize);
        var statuses = ContentEndpoints.Split(q["status"]);
        if (statuses.Any(s => !JobStatus.All.Contains(s, StringComparer.Ordinal)))
        {
            return Problems.BadRequest("Admin.StatusMustBeOneOf", string.Join(" / ", JobStatus.All));
        }

        var result = await queue.QueryAsync(new JobQuery { Statuses = statuses, Type = ContentEndpoints.Value(q["type"]), PluginId = ContentEndpoints.Value(q["plugin"]), Page = page, PageSize = size }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<JobResponse>([.. result.Items.Select(Mappers.ToResponse)], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetJobAsync(long id, IJobQueue queue, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var job = await queue.GetAsync(id, cancellationToken);
        return job is null ? Problems.NotFound("Admin.JobDoesNotExist", id) : Results.Ok(Mappers.ToResponse(job));
    }

    private static async Task<IResult> EnqueueAsync(JobEnqueueRequest body, IJobQueue queue, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Type))
        {
            return Problems.BadRequest("Admin.TheJobTypeIsRequired");
        }

        using var empty = JsonDocument.Parse("{}");
        var job = await queue.EnqueueJsonAsync(body.Type, body.Payload ?? empty.RootElement, new JobEnqueueOptions { RunAt = body.RunAt, UniqueKey = body.UniqueKey }, cancellationToken);
        return Results.Created($"/api/v1/admin/jobs/{job.Id}", Mappers.ToResponse(job));
    }

    private static async Task<IResult> RunAsync(IJobRunner runner, IJobQueue queue, CancellationToken cancellationToken)
    {
        var scheduled = await runner.ScheduleDueAsync(cancellationToken);
        var executed = await runner.RunPendingAsync(cancellationToken: cancellationToken);
        return Results.Ok(new JobRunResponse(scheduled, executed, await queue.CountsAsync(cancellationToken)));
    }

    private static async Task<IResult> RetryAsync(long id, IJobQueue queue, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var job = await queue.RetryAsync(id, cancellationToken);
        return job is null ? Problems.NotFound("Admin.JobDoesNotExist", id) : Results.Ok(Mappers.ToResponse(job));
    }

    private static async Task<IResult> DeleteJobAsync(long id, IJobQueue queue, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await queue.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound("Admin.JobDoesNotExistOrIsRunning", id);
}
