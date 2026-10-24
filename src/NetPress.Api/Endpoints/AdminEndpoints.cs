using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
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
        var plugins = api.MapGroup("/admin/plugins").WithTags("管理 · 插件").RequireCapability(Capabilities.SitePlugins);
        plugins.MapGet("/", ListPluginsAsync).WithName("ListPlugins");
        plugins.MapGet("/installed", ListInstalledPackages).WithName("ListInstalledPluginPackages").WithSummary("已安装的插件包：来源、哈希、签名者（装了不等于启用）");
        plugins.MapGet("/search", SearchPackagesAsync).WithName("SearchPluginPackages").WithSummary("在配置的插件源里搜索包：q、take");
        plugins.MapPost("/install", InstallUploadAsync).WithName("InstallPluginPackage").WithSummary("上传安装（multipart/form-data：file、sha256、force、enable、audit）").DisableAntiforgery();
        plugins.MapPost("/install-from-source", InstallFromSourceAsync).WithName("InstallPluginPackageFromSource").WithSummary("从插件源安装（id、version、source、sha256、force、enable、audit）");
        plugins.MapDelete("/{id}/package", UninstallPackageAsync).WithName("UninstallPluginPackage").WithSummary("删除已安装的包（version 指定版本，省略为全部版本）；已启用的先停用。deleteData=true 时先让插件自己收拾（卸载回调删自己的表），再删它的文档存储、设置与激活状态");
        plugins.MapGet("/updates", ListUpdates).WithName("ListPluginUpdates").WithSummary("上次检查到的可用更新与更新后的观察期（不查源）");
        plugins.MapPost("/updates/check", CheckUpdatesAsync).WithName("CheckPluginUpdates").WithSummary("对已启用的已安装插件查一遍插件源，返回可用更新");
        plugins.MapPost("/{id}/update", UpdatePluginAsync).WithName("UpdatePlugin").WithSummary("更新到某个版本（查询串或体里的 version，省略为源上最新）：装包 → 切站点描述 → 重建 Shell；不可变部署模式 403，没启用 404，构建失败 422（站点仍在旧版本）");
        plugins.MapPost("/{id}/rollback", RollbackPluginAsync).WithName("RollbackPlugin").WithSummary("回滚到激活状态里记的上一版本（包必须还在）；回滚不触发升级回调");
        plugins.MapPost("/{id}/resume", ResumePluginAsync).WithName("ResumePlugin").WithSummary("恢复被熔断暂停的插件：清暂停标记、加回站点描述并重建 Shell；没被熔断 404");
        plugins.MapPut("/{id}/auto-update", SetAutoUpdateAsync).WithName("SetPluginAutoUpdate").WithSummary("开关自动更新（体 enabled）：定时检查到新版本就更新；插件没有激活记录 404");
        plugins.MapPost("/{id}/suspend", SuspendPluginAsync).WithName("SuspendPlugin").WithSummary("手动熔断（体 reason）：从站点描述里拿掉它与依赖它的插件并记下原因；内置模块或没启用 409");
        plugins.MapPost("/{id}/enable", (HttpContext http, string id, IPluginCatalog catalog, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken ct) => TogglePluginAsync(id, enable: true, catalog, shells, store, context, withDependents: false, ct)).WithName("EnablePlugin");
        plugins.MapPost("/{id}/disable", (HttpContext http, string id, IPluginCatalog catalog, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken ct) => TogglePluginAsync(id, enable: false, catalog, shells, store, context, Flag(http, "withDependents"), ct))
            .WithName("DisablePlugin")
            .WithSummary("停用插件（重建 Shell，不重启进程）：还有已启用的插件必需地依赖它时 409，detail 里列出它们、extensions.dependents 是 ID 数组；withDependents=true 则把它们一并停用");

        var themes = api.MapGroup("/admin/themes").WithTags("管理 · 主题").RequireCapability(Capabilities.SiteThemes);
        themes.MapGet("/", ListThemes).WithName("ListThemes");
        themes.MapPost("/{id}/activate", ActivateThemeAsync).WithName("ActivateTheme");
        themes.MapDelete("/preview", StopPreview).WithName("StopThemePreview").WithSummary("结束预览：删 cookie，前台回到当前主题");
        themes.MapPost("/{id}/preview", StartPreviewAsync).WithName("StartThemePreview").WithSummary("开始预览：主题能构建就签发 cookie，此后只有自己的前台请求用候选主题渲染；站点不变");
        themes.MapGet("/{id}/templates", ListTemplatesAsync).WithName("ListTemplateOverrides").WithSummary("某个主题的模板覆盖（五层查找的第一层）");
        themes.MapGet("/{id}/templates/{*path}", GetTemplateAsync).WithName("GetTemplateOverride");
        themes.MapPut("/{id}/templates/{*path}", SaveTemplateAsync).WithName("SaveTemplateOverride").WithSummary("保存模板覆盖：先校验，错误 422，警告随响应返回；改动立即生效");
        themes.MapDelete("/{id}/templates/{*path}", DeleteTemplateAsync).WithName("DeleteTemplateOverride");
        themes.MapGet("/{id}/regions", ListRegionsAsync).WithName("ListRegions");
        themes.MapGet("/{id}/regions/{region}", GetRegionAsync).WithName("GetRegion");
        themes.MapPut("/{id}/regions/{region}", SaveRegionAsync).WithName("SaveRegion").WithSummary("保存区域里的区块（按当前用户的能力清洗）");
        themes.MapDelete("/{id}/regions/{region}", DeleteRegionAsync).WithName("DeleteRegion");
        themes.MapGet("/{id}/options", GetOptionsAsync).WithName("GetThemeOptions").WithSummary("主题选项：清单里的声明、已存的值与叠加默认值之后的有效值");
        themes.MapPut("/{id}/options", SaveOptionsAsync).WithName("SaveThemeOptions").WithSummary("只替换选项值（变体与用户样式不动）：按声明校验，不合法 422");
        themes.MapGet("/{id}/variations", ListVariationsAsync).WithName("ListThemeVariations").WithSummary("可选的风格变体（含父主题的），标出当前选中的那个");
        themes.MapGet("/{id}/settings", GetSettingsAsync).WithName("GetThemeSettings").WithSummary("某个主题存的整套设置：变体、选项值、用户全局样式");
        themes.MapPut("/{id}/settings", SaveSettingsAsync).WithName("SaveThemeSettings").WithSummary("整体替换整套设置，没给的属性按清空算；不合法 422");
        themes.MapDelete("/{id}/settings", DeleteSettingsAsync).WithName("DeleteThemeSettings").WithSummary("清空某个主题存的设置，回到主题默认");

        var jobs = api.MapGroup("/admin/jobs").WithTags("管理 · 任务").RequireCapability(Capabilities.SiteDiagnostics);
        jobs.MapGet("/", ListJobsAsync).WithName("ListJobs").WithSummary("任务队列：status、type、page、pageSize");
        jobs.MapGet("/{id:long}", GetJobAsync).WithName("GetJob");
        jobs.MapPost("/", EnqueueAsync).WithName("EnqueueJob").WithSummary("入队（type、payload、runAt、uniqueKey）");
        jobs.MapPost("/run", RunAsync).WithName("RunJobs").WithSummary("手动跑一轮：入队到点的周期任务并执行");
        jobs.MapPost("/{id:long}/retry", RetryAsync).WithName("RetryJob");
        jobs.MapDelete("/{id:long}", DeleteJobAsync).WithName("DeleteJob");
    }

    private static async Task<IResult> ListPluginsAsync(IPluginCatalog catalog, IPluginStateStore states, IPluginUpdater updater, ShellBuildContext context, CancellationToken cancellationToken)
    {
        await catalog.RefreshAsync(cancellationToken);
        // 已安装的包可能同时装着几个版本：只有描述里指定的那个版本算启用；内置 / 开发目录只有一个版本，描述里的版本号过时也算
        var enabledVersions = context.Descriptor.Plugins.ToDictionary(static p => p.Id, static p => p.Version, StringComparer.Ordinal);
        var all = await states.LoadAsync(cancellationToken);
        var updates = updater.Available.ToDictionary(static u => u.Id, static u => u.Latest.ToNormalizedString(), StringComparer.Ordinal);
        var list = catalog.Plugins
            .OrderBy(static p => p.Id, StringComparer.Ordinal)
            .Select(p =>
            {
                var state = all.GetValueOrDefault(p.Id);
                var isEnabled = enabledVersions.TryGetValue(p.Id, out var enabledVersion) && (p.Origin != PluginOrigin.Installed || enabledVersion == p.Version);
                return new PluginResponse(
                    p.Id,
                    p.Manifest.Name,
                    p.Version.ToString(),
                    p.Manifest.Description,
                    p.Origin.ToString().ToLowerInvariant(),
                    isEnabled,
                    isEnabled ? [.. PluginDependents.Of(catalog, context.Descriptor, p.Id)] : [],
                    state?.IsSuspended ?? false,
                    state?.SuspendedReason,
                    state?.AutoUpdate ?? false,
                    updates.GetValueOrDefault(p.Id));
            })
            .ToList();
        return Results.Ok(new PluginsResponse(context.Descriptor.Version, list, [.. catalog.Problems.Select(static p => new PluginProblemResponse(p.Path, p.Message))]));
    }

    private static IResult ListUpdates(IPluginUpdater updater) => Results.Ok(Describe(updater));

    private static async Task<IResult> CheckUpdatesAsync(IPluginUpdater updater, CancellationToken cancellationToken)
    {
        _ = await updater.CheckAsync(cancellationToken);
        return Results.Ok(Describe(updater));
    }

    private static async Task<IResult> UpdatePluginAsync(HttpContext http, string id, IPluginUpdater updater, CancellationToken cancellationToken)
    {
        var version = await ReadVersionAsync(http, cancellationToken);
        if (version is { Length: > 0 } && !SemanticVersion.TryParse(version, out _))
        {
            return Problems.BadRequest($"version 不是合法的语义版本：{version}");
        }

        return Switched(id, await updater.UpdateAsync(id, version, cancellationToken), "无法更新");
    }

    private static async Task<IResult> RollbackPluginAsync(string id, IPluginUpdater updater, CancellationToken cancellationToken) =>
        Switched(id, await updater.RollbackAsync(id, cancellationToken), "无法回滚");

    private static async Task<IResult> ResumePluginAsync(string id, PluginCircuitBreaker breaker, CancellationToken cancellationToken) =>
        Switched(id, await breaker.ResumeAsync(id, cancellationToken), "无法恢复");

    private static async Task<IResult> SetAutoUpdateAsync(string id, PluginAutoUpdateRequest body, IPluginUpdater updater, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        return await updater.SetAutoUpdateAsync(id, body.Enabled, cancellationToken)
            ? Results.Ok(new PluginSwitchResponse(id, null, null, body.Enabled ? "已开启自动更新" : "已关闭自动更新"))
            : Problems.NotFound($"插件 {id} 没有激活记录（没启用过就没有），不能设自动更新");
    }

    private static async Task<IResult> SuspendPluginAsync(string id, PluginSuspendRequest body, PluginCircuitBreaker breaker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var reason = string.IsNullOrWhiteSpace(body.Reason) ? "管理员手动停用并标记" : body.Reason;
        var result = await breaker.SuspendAsync(id, reason, cancellationToken);
        return Switched(id, result.Succeeded ? result with { Message = result.Message is null ? reason : $"{reason}；{result.Message}" } : result, "无法熔断");
    }

    private static PluginUpdatesResponse Describe(IPluginUpdater updater) => new(
        [.. updater.Available.Select(DiagnosticsEndpoints.DescribeUpdate)],
        [.. updater.Observations.Select(DiagnosticsEndpoints.DescribeObservation)]);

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
    private static IResult Switched(string id, PluginUpdateResult result, string title)
    {
        if (result.Succeeded)
        {
            return Results.Ok(new PluginSwitchResponse(id, result.From?.ToNormalizedString(), result.To?.ToNormalizedString(), result.Message));
        }

        var message = result.Message ?? $"{title} {id}";
        return result.Code switch
        {
            "immutable" => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "不可变部署模式", detail: message),
            "not-enabled" or "not-suspended" or "not-installed" => Problems.NotFound(message),
            "built-in" or "auto-suspend-disabled" or "same-version" => Problems.Conflict(message),
            _ => Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: title, detail: message),
        };
    }

    private static async Task<IResult> TogglePluginAsync(string id, bool enable, IPluginCatalog catalog, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, bool withDependents, CancellationToken cancellationToken)
    {
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = context.Descriptor;
        var plugins = descriptor.Plugins.ToList();
        var index = plugins.FindIndex(p => p.Id == id);
        if (enable)
        {
            if (index >= 0)
            {
                return Results.Ok(Describe(descriptor));
            }

            var candidates = catalog.Find(id);
            if (candidates.Count == 0)
            {
                return Problems.NotFound($"插件 {id} 没有安装");
            }

            plugins.Add(new PluginRef(id, candidates[0].Version));
        }
        else
        {
            if (index < 0)
            {
                return Results.Ok(Describe(descriptor));
            }

            // 依赖它的已启用插件：不一并停用的话，下次构建会在 Resolve 步失败，所以默认拒绝
            var dependents = PluginDependents.Of(catalog, descriptor, id);
            if (dependents.Count > 0 && !withDependents)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "冲突",
                    detail: $"停用 {id} 会让依赖它的插件启动失败：{string.Join("、", dependents)}；加 withDependents=true 一并停用",
                    extensions: new Dictionary<string, object?> { ["dependents"] = dependents.ToArray() });
            }

            _ = plugins.RemoveAll(p => p.Id == id || dependents.Contains(p.Id, StringComparer.Ordinal));
        }

        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, shells, store, cancellationToken);
    }

    /// <summary>查询串里的开关：<c>?name=true</c>（大小写不限）为真。</summary>
    private static bool Flag(HttpContext http, string name) =>
        string.Equals(ContentEndpoints.Value(http.Request.Query[name]), "true", StringComparison.OrdinalIgnoreCase);

    private static IResult ListInstalledPackages(IPluginInstaller installer) =>
        Results.Ok(installer.Installed().Select(static p => new InstalledPluginResponse(p.Id, p.Version, p.Sha256, p.InstalledAt, p.Source, p.Signer, p.Fingerprint)).ToArray());

    private static async Task<IResult> SearchPackagesAsync(HttpContext http, IPluginInstaller installer, CancellationToken cancellationToken)
    {
        var query = ContentEndpoints.Value(http.Request.Query["q"]) ?? "";
        var take = Math.Clamp(Paging.ReadInt(http.Request.Query["take"], 20), 1, 100);
        var packages = await installer.SearchAsync(query, take, cancellationToken);
        return Results.Ok(packages.Select(static p => new PluginPackageResponse(p.Id, p.Version, p.Title, p.Description, p.Authors, p.Source)).ToArray());
    }

    /// <summary>上传一个 nupkg 安装：审计不过 422（体里带发现），不可变部署模式 403。<paramref name="enable"/> 为真时顺带写进站点描述并重建 Shell。</summary>
    /// <param name="file">nupkg。</param>
    /// <param name="sha256">期望的包哈希。</param>
    /// <param name="force">越过审计里的错误。</param>
    /// <param name="enable">装完顺带启用。</param>
    /// <param name="audit">查漏洞库（缺省查）。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="catalog">插件目录。</param>
    /// <param name="shells">Shell 宿主。</param>
    /// <param name="store">站点描述存储。</param>
    /// <param name="context">当前 Shell 的构建上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallUploadAsync(
        IFormFile file,
        [FromForm] string? sha256,
        [FromForm] bool? force,
        [FromForm] bool? enable,
        [FromForm] bool? audit,
        IPluginInstaller installer,
        IPluginCatalog catalog,
        ShellHost shells,
        IShellDescriptorStore store,
        ShellBuildContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        var options = new PluginInstallOptions { ExpectedSha256 = sha256, Force = force ?? false, Audit = audit ?? true };
        await using var stream = file.OpenReadStream();
        var result = await installer.InstallAsync(stream, options, cancellationToken);
        return await CompleteInstallAsync(result, enable ?? false, catalog, shells, store, context, cancellationToken);
    }

    /// <summary>从配置的插件源按 ID 安装；源里没有这个包 404。</summary>
    /// <param name="body">包 ID 与选项。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="catalog">插件目录。</param>
    /// <param name="shells">Shell 宿主。</param>
    /// <param name="store">站点描述存储。</param>
    /// <param name="context">当前 Shell 的构建上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallFromSourceAsync(
        PluginSourceInstallRequest body,
        IPluginInstaller installer,
        IPluginCatalog catalog,
        ShellHost shells,
        IShellDescriptorStore store,
        ShellBuildContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return Problems.BadRequest("要给包 ID");
        }

        var options = new PluginInstallOptions { ExpectedSha256 = body.Sha256, Force = body.Force, Audit = body.Audit, Source = body.Source };
        var result = await installer.InstallAsync(body.Id, body.Version, options, cancellationToken);
        return await CompleteInstallAsync(result, body.Enable, catalog, shells, store, context, cancellationToken);
    }

    private static async Task<IResult> UninstallPackageAsync(HttpContext http, string id, IPluginInstaller installer, CancellationToken cancellationToken)
    {
        SemanticVersion? version = null;
        if (ContentEndpoints.Value(http.Request.Query["version"]) is { } raw && !SemanticVersion.TryParse(raw, out version))
        {
            return Problems.BadRequest($"version 不是合法的语义版本：{raw}");
        }

        var result = await installer.UninstallAsync(id, version, Flag(http, "deleteData"), cancellationToken);
        if (result.Succeeded)
        {
            return Results.NoContent();
        }

        var message = result.Message ?? $"卸载插件包 {id} 失败";
        return result.Code switch
        {
            "immutable" => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "不可变部署模式", detail: message),
            "enabled" => Problems.Conflict(message),
            "not-installed" => Problems.NotFound(message),
            _ => Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "无法卸载", detail: message),
        };
    }

    /// <summary>安装结果 → HTTP：不可变部署模式 403、源里没有 404、其余失败 422（体里带发现），成功 200（可顺带启用）。</summary>
    private static async Task<IResult> CompleteInstallAsync(PluginInstallResult result, bool enable, IPluginCatalog catalog, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken cancellationToken)
    {
        var response = DescribeInstall(result);
        if (!result.Succeeded)
        {
            if (result.Findings.FirstOrDefault(static f => string.Equals(f.Code, "runtime-install-disabled", StringComparison.Ordinal)) is { } disabled)
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "不可变部署模式", detail: disabled.Message);
            }

            if (result.Findings.FirstOrDefault(static f => f.Code is "not-found" or "source") is { } missing)
            {
                return Problems.NotFound(missing.Message);
            }

            return Results.Json(response, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        if (!enable)
        {
            return Results.Ok(response);
        }

        var toggled = await TogglePluginAsync(result.Id!, enable: true, catalog, shells, store, context, withDependents: false, cancellationToken);
        if (toggled is IValueHttpResult<DescriptorResponse> { Value: { } descriptor })
        {
            return Results.Ok(response with { Descriptor = descriptor });
        }

        // 包已落盘，只是没能带着它重建 Shell：状态码与 step / pluginId 照 ApplyAsync 的来，detail 说清包已装好
        var problem = (toggled as ProblemHttpResult)?.ProblemDetails;
        return Results.Problem(
            statusCode: problem?.Status ?? StatusCodes.Status422UnprocessableEntity,
            title: problem?.Title ?? "启用失败",
            detail: $"插件包 {result.Id} {result.Version?.ToNormalizedString()} 已安装，但启用它时失败：{problem?.Detail}",
            extensions: problem?.Extensions);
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

    private static IResult ListThemes(IThemeCatalog themes, ShellBuildContext context) =>
        Results.Ok(themes.List().Select(t => new ThemeResponse(t.Id, t.Name, t.Version, t.Description, t.Parent, t.Id == context.Descriptor.Theme, t.Assembly)).ToArray());

    /// <summary>开始预览：主题不存在 404，构建失败（或不是登录用户）422。预览当前主题也允许，只是看不出区别。</summary>
    /// <param name="http">当前请求（cookie 写在它的响应上）。</param>
    /// <param name="id">候选主题。</param>
    /// <param name="preview">预览服务。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主题、过期时间与前台地址。</returns>
    private static async Task<IResult> StartPreviewAsync(HttpContext http, string id, IThemePreview preview, CancellationToken cancellationToken)
    {
        try
        {
            var expiresAt = await preview.StartAsync(http, id, cancellationToken);
            return Results.Ok(new ThemePreviewResponse(id, expiresAt, "/"));
        }
        catch (KeyNotFoundException ex)
        {
            return Problems.NotFound(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "无法预览", detail: ex.Message);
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

    private static async Task<IResult> ActivateThemeAsync(string id, IThemeCatalog themes, ShellHost shells, IShellDescriptorStore store, ShellBuildContext context, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        var descriptor = context.Descriptor;
        if (descriptor.Theme == id)
        {
            return Results.Ok(Describe(descriptor));
        }

        return await ApplyAsync(descriptor with { Version = descriptor.Version + 1, Theme = id }, shells, store, cancellationToken);
    }

    private static async Task<IResult> ListTemplatesAsync(string id, IThemeCatalog themes, ITemplateOverrideStore overrides, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        return Results.Ok((await overrides.ListAsync(id, cancellationToken)).Select(o => new TemplateOverrideResponse(o.ThemeId, o.Path, o.Content, o.UpdatedAt, o.Version, null)).ToArray());
    }

    private static async Task<IResult> GetTemplateAsync(string id, string path, ITemplateOverrideStore overrides, CancellationToken cancellationToken)
    {
        var item = await overrides.GetAsync(id, path, cancellationToken);
        return item is null ? Problems.NotFound($"主题 {id} 没有 {path} 的覆盖") : Results.Ok(new TemplateOverrideResponse(item.ThemeId, item.Path, item.Content, item.UpdatedAt, item.Version, null));
    }

    private static async Task<IResult> SaveTemplateAsync(string id, string path, TemplateWriteRequest body, IThemeCatalog themes, ITemplateOverrideStore overrides, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        var result = await overrides.SaveAsync(id, path, body.Content, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var saved = result.Override!;
        return Results.Ok(new TemplateOverrideResponse(saved.ThemeId, saved.Path, saved.Content, saved.UpdatedAt, saved.Version, result.Warnings.Count > 0 ? result.Warnings : null));
    }

    private static async Task<IResult> DeleteTemplateAsync(string id, string path, ITemplateOverrideStore overrides, CancellationToken cancellationToken) =>
        await overrides.DeleteAsync(id, path, cancellationToken) ? Results.NoContent() : Problems.NotFound($"主题 {id} 没有 {path} 的覆盖");

    private static async Task<IResult> ListRegionsAsync(string id, IThemeCatalog themes, IRegionStore regions, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        return Results.Ok((await regions.ListAsync(id, cancellationToken)).Select(static r => new RegionResponse(r.ThemeId, r.Region, r.Body, r.UpdatedAt, r.Version)).ToArray());
    }

    private static async Task<IResult> GetRegionAsync(string id, string region, IRegionStore regions, CancellationToken cancellationToken)
    {
        var item = await regions.GetAsync(id, region, cancellationToken);
        return item is null ? Problems.NotFound($"主题 {id} 的区域 {region} 没有内容") : Results.Ok(new RegionResponse(item.ThemeId, item.Region, item.Body, item.UpdatedAt, item.Version));
    }

    private static async Task<IResult> SaveRegionAsync(string id, string region, RegionWriteRequest body, IThemeCatalog themes, IRegionStore regions, CancellationToken cancellationToken)
    {
        var manifest = themes.Find(id);
        if (manifest is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        if (!manifest.Regions.ContainsKey(region))
        {
            return Problems.BadRequest($"主题 {id} 没有声明区域 {region}，可选：{string.Join("、", manifest.Regions.Keys)}");
        }

        var tree = body.Body ?? (body.Text is { } text ? Blocks.BlockTree.FromText(text) : null);
        if (tree is null)
        {
            return Problems.BadRequest("要给 body（区块树）或 text");
        }

        var saved = await regions.SaveAsync(id, region, tree, cancellationToken);
        return Results.Ok(new RegionResponse(saved.ThemeId, saved.Region, saved.Body, saved.UpdatedAt, saved.Version));
    }

    private static async Task<IResult> DeleteRegionAsync(string id, string region, IRegionStore regions, CancellationToken cancellationToken) =>
        await regions.DeleteAsync(id, region, cancellationToken) ? Results.NoContent() : Problems.NotFound($"主题 {id} 的区域 {region} 没有内容");

    private static async Task<IResult> GetOptionsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        return Results.Ok(DescribeOptions(settings.Declarations(id), await settings.GetAsync(id, cancellationToken)));
    }

    private static async Task<IResult> SaveOptionsAsync(string id, ThemeOptionsWriteRequest body, IThemeCatalog themes, IThemeSettingsStore settings, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        var current = await settings.GetAsync(id, cancellationToken);
        var result = await settings.SaveAsync(id, current with { Options = body.Values }, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.Ok(DescribeOptions(settings.Declarations(id), result.Settings!));
    }

    private static async Task<IResult> ListVariationsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        var active = (await settings.GetAsync(id, cancellationToken)).Variation;
        return Results.Ok(settings.Variations(id).Select(v => new ThemeVariationResponse(v.Id, v.Title, string.Equals(v.Id, active, StringComparison.Ordinal))).ToArray());
    }

    private static async Task<IResult> GetSettingsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        return Results.Ok(DescribeSettings(await settings.GetAsync(id, cancellationToken)));
    }

    private static async Task<IResult> SaveSettingsAsync(string id, ThemeSettingsWriteRequest body, IThemeCatalog themes, IThemeSettingsStore settings, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        var next = new ThemeSettings { Variation = body.Variation, Options = body.Options, Styles = body.Styles };
        var result = await settings.SaveAsync(id, next, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.Ok(DescribeSettings(result.Settings!));
    }

    private static async Task<IResult> DeleteSettingsAsync(string id, IThemeCatalog themes, IThemeSettingsStore settings, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            return Problems.NotFound($"主题 {id} 不存在");
        }

        var result = await settings.SaveAsync(id, ThemeSettings.Empty, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.NoContent();
    }

    private static ThemeSettingsResponse DescribeSettings(ThemeSettings settings) => new(settings.Variation, settings.Options, settings.Styles);

    private static ThemeOptionsResponse DescribeOptions(IReadOnlyList<ThemeOptionDeclaration> declarations, ThemeSettings settings)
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

        return new ThemeOptionsResponse([.. declarations.Select(DescribeDeclaration)], values, effective);
    }

    private static ThemeOptionDeclarationResponse DescribeDeclaration(ThemeOptionDeclaration declaration) =>
        new(declaration.Name, declaration.Type, declaration.Label, declaration.Group, declaration.Description, declaration.Default, declaration.Options, [.. declaration.Item.Select(DescribeDeclaration)]);

    private static JsonNode? ToNode(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => JsonObject.Create(element),
        JsonValueKind.Array => JsonArray.Create(element),
        _ => JsonValue.Create(element),
    };

    private static async Task<IResult> ApplyAsync(ShellDescriptor next, ShellHost shells, IShellDescriptorStore store, CancellationToken cancellationToken)
    {
        var result = await shells.ReloadAsync(next, cancellationToken);
        if (!result.Succeeded)
        {
            var error = result.Error!;
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Shell 构建失败，站点描述未改动", detail: error.Message, extensions: new Dictionary<string, object?> { ["step"] = error.Step.ToString(), ["pluginId"] = error.PluginId });
        }

        try
        {
            await store.SaveAsync(next, CancellationToken.None);
        }
        catch (ShellDescriptorConflictException ex)
        {
            return Problems.Conflict(ex.Message);
        }

        return Results.Ok(Describe(next));
    }

    private static DescriptorResponse Describe(ShellDescriptor descriptor) => new(descriptor.Version, descriptor.Theme, [.. descriptor.Plugins.Select(static p => p.Id)]);

    private static async Task<IResult> ListJobsAsync(HttpContext http, IJobQueue queue, ApiOptions options, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, JobQuery.DefaultPageSize, options.MaxPageSize);
        var statuses = ContentEndpoints.Split(q["status"]);
        if (statuses.Any(s => !JobStatus.All.Contains(s, StringComparer.Ordinal)))
        {
            return Problems.BadRequest($"状态只能是：{string.Join(" / ", JobStatus.All)}");
        }

        var result = await queue.QueryAsync(new JobQuery { Statuses = statuses, Type = ContentEndpoints.Value(q["type"]), PluginId = ContentEndpoints.Value(q["plugin"]), Page = page, PageSize = size }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<JobResponse>([.. result.Items.Select(Mappers.ToResponse)], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetJobAsync(long id, IJobQueue queue, CancellationToken cancellationToken)
    {
        var job = await queue.GetAsync(id, cancellationToken);
        return job is null ? Problems.NotFound($"任务 {id} 不存在") : Results.Ok(Mappers.ToResponse(job));
    }

    private static async Task<IResult> EnqueueAsync(JobEnqueueRequest body, IJobQueue queue, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Type))
        {
            return Problems.BadRequest("要给任务类型 type");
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

    private static async Task<IResult> RetryAsync(long id, IJobQueue queue, CancellationToken cancellationToken)
    {
        var job = await queue.RetryAsync(id, cancellationToken);
        return job is null ? Problems.NotFound($"任务 {id} 不存在") : Results.Ok(Mappers.ToResponse(job));
    }

    private static async Task<IResult> DeleteJobAsync(long id, IJobQueue queue, CancellationToken cancellationToken) =>
        await queue.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound($"任务 {id} 不存在或正在执行");
}
