using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Audit;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Localization;
using NetPress.Themes;
using NetPress.Users;
using NuGet.Versioning;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/admin/themes</c> 下的主题包（<c>site:themes</c>）：上传安装、从主题源安装、从地址安装、同 ID 已装时用暂存的包替换或丢弃、
/// 删除装进安装根的主题、搜索主题源、已安装列表、检查与执行更新。都走宿主的 <see cref="IThemeInstaller"/>（签名、哈希、大小上限、不可变部署、源都读 <c>Plugins:*</c>）。
/// 包里带程序集等于在站点上执行代码，所以上传者还要有 <c>site:plugins</c>（<see cref="ThemeInstallOptions.AllowAssembly"/>）。
/// 装了不等于启用；更新的是当前主题链上的主题时安装器重建 Shell（结果的 <c>shell</c>）。成功的安装、替换、更新与删除写审计日志。
/// </summary>
internal static class ThemePackageEndpoints
{
    /// <summary>「主题安装成功。」</summary>
    private static readonly string InstalledMessage = I18n.Mark("ThemeInstallPage.TheThemeWasInstalledSuccessfully");

    /// <summary>「主题安装失败。」</summary>
    private static readonly string InstallFailedMessage = I18n.Mark("ThemeInstallPage.TheThemeCouldNotBeInstalled");

    /// <summary>「主题升级失败。」</summary>
    private static readonly string UpdateFailedMessage = I18n.Mark("ThemeInstallPage.TheThemeCouldNotBeUpgraded");

    /// <summary>映射到主题分组（已要求 <c>site:themes</c>）。</summary>
    /// <param name="themes">主题分组。</param>
    public static void Map(RouteGroupBuilder themes)
    {
        ArgumentNullException.ThrowIfNull(themes);
        themes.MapGet("/installed", ListInstalled).WithName("ListInstalledThemePackages").WithSummary("装进安装根的主题包：版本、哈希、来源、签名者（每个主题一条，即 current 指着的版本）");  // i18n: ignore
        themes.MapGet("/search", SearchAsync).WithName("SearchThemePackages").WithSummary("在配置的源里搜主题包（packageType NetPressTheme 或标签 netpress-theme）：q、take");  // i18n: ignore
        themes.MapPost("/install", InstallUploadAsync)
            .WithName("InstallThemePackage")
            .WithSummary("上传安装（multipart/form-data：file 为 zip 或 nupkg，sha256、force、replace、audit）：新装 201，替换 200；同 ID 已装而没给 replace 时 409（比较表 uploaded / current，能替换时带 pendingId）；包里带程序集还要 site:plugins")  // i18n: ignore
            .DisableAntiforgery()
            .WithPackageUploadLimit()
            .MarkLongOperation();
        themes.MapPost("/install-from-source", InstallFromSourceAsync).WithName("InstallThemePackageFromSource").WithSummary("从主题源安装（id 即主题 ID，version、source、sha256、force、replace、audit）；源里没有 404").MarkLongOperation();  // i18n: ignore
        themes.MapPost("/install-from-url", InstallFromUrlAsync)
            .WithName("InstallThemePackageFromUrl")
            .WithSummary("从地址安装（url 为 zip 或 nupkg 静态文件的 http / https 地址，sha256、force、replace、audit）：结果同上传安装；地址不合法 400（code url），缺省不从本机与内网地址下载（Plugins:AllowPrivatePackageUrls），被拒（private-address）与下载失败（download）422")  // i18n: ignore
            .MarkLongOperation();
        themes.MapPost("/install/{pending}/replace", ReplaceAsync).WithName("ReplaceInstalledTheme").WithSummary("使用上传的版本替换已安装版本（409 给的 pendingId）；暂存已过期 404").MarkLongOperation();  // i18n: ignore
        themes.MapDelete("/install/{pending}", DiscardAsync).WithName("DiscardPendingTheme").WithSummary("取消并返回：丢掉暂存的包；不存在 404");  // i18n: ignore
        themes.MapDelete("/{id}/package", DeleteAsync).WithName("DeleteThemePackage").WithSummary("删除装进安装根的主题（只删文件；deleteData=true 连它的设置、模板覆盖与区域一起删）：随部署的、当前主题、当前主题的父主题、文件被占用 409，没装 404，不可变部署 403").MarkLongOperation();  // i18n: ignore
        themes.MapGet("/updates", ListUpdates).WithName("ListThemeUpdates").WithSummary("上次检查到的主题可用更新（不查源）");  // i18n: ignore
        themes.MapPost("/updates/check", CheckUpdatesAsync).WithName("CheckThemeUpdates").WithSummary("对有来源记录的已安装主题查一遍源，返回可用更新").MarkLongOperation();  // i18n: ignore
        themes.MapPost("/{id}/update", UpdateAsync).WithName("UpdateTheme").WithSummary("从源更新到某个版本（?version=，省略为最新稳定版）：更新的是当前主题链上的主题时重建 Shell，失败 422 且站点仍是旧版本；随部署的或没装 404，上传装的（没有来源）409").MarkLongOperation();  // i18n: ignore
    }

    /// <summary>主题要求没满足的一项 → 响应（启用主题的 409 与安装结果的 <c>shell.missing</c> 共用）。</summary>
    /// <param name="problem">问题。</param>
    /// <returns>响应。</returns>
    internal static ThemeRequirementResponse DescribeRequirement(ThemeRequirementProblem problem) =>
        new(problem.Code, problem.ThemeId, problem.Subject, problem.Constraint, problem.Message);

    /// <summary>Shell 变更 → 响应。</summary>
    /// <param name="change">变更结果。</param>
    /// <returns>响应。</returns>
    internal static ThemeShellResponse DescribeShell(ShellChangeResult change) => new(
        change.Kind switch
        {
            ShellChangeKind.Applied => "applied",
            ShellChangeKind.Unchanged => "unchanged",
            ShellChangeKind.NotFound => "not-found",
            ShellChangeKind.Blocked => "blocked",
            ShellChangeKind.BuildFailed => "build-failed",
            ShellChangeKind.Conflict => "conflict",
            _ => "unmet",
        },
        change.Version,
        change.Message,
        change.Step,
        change.PluginId,
        [.. change.Missing.Select(DescribeRequirement)],
        [.. change.AutoEnabled.Select(static p => p.Id)]);

    private static IResult ListInstalled(IThemeInstaller installer) =>
        Results.Ok(installer.Installed().Select(static p => new InstalledThemeResponse(p.Id, p.Version, p.Sha256, p.InstalledAt, p.Source, p.Signer, p.Fingerprint, p.PackageId)).ToArray());

    private static async Task<IResult> SearchAsync(HttpContext http, IThemeInstaller installer, CancellationToken cancellationToken)
    {
        var query = ContentEndpoints.Value(http.Request.Query["q"]) ?? "";
        var take = Math.Clamp(Paging.ReadInt(http.Request.Query["take"], 20), 1, 100);
        var packages = await installer.SearchAsync(query, take, cancellationToken);
        return Results.Ok(packages.Select(static p => new PluginPackageResponse(p.Id, p.Version, p.Title, p.Description, p.Authors, p.Source)).ToArray());
    }

    /// <summary>上传一个 zip 或 nupkg 安装。</summary>
    /// <param name="http">当前请求（权限、审计）。</param>
    /// <param name="file">包。</param>
    /// <param name="sha256">期望的包哈希。</param>
    /// <param name="force">越过审计里的错误。</param>
    /// <param name="replace">同 ID 已装时直接替换。</param>
    /// <param name="audit">审计（缺省审）。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="checker">能力判定（带程序集要 <c>site:plugins</c>）。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallUploadAsync(
        HttpContext http,
        IFormFile file,
        [FromForm] string? sha256,
        [FromForm] bool? force,
        [FromForm] bool? replace,
        [FromForm] bool? audit,
        IThemeInstaller installer,
        ICapabilityChecker checker,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var options = new ThemeInstallOptions
        {
            ExpectedSha256 = sha256,
            Force = force ?? false,
            Replace = replace ?? false,
            Audit = audit ?? true,
            AllowAssembly = await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken),
        };
        ThemeInstallResult result;
        await using (var stream = file.OpenReadStream())
        {
            result = await installer.InstallAsync(stream, options, cancellationToken);
        }

        return await CompleteAsync(http, installer, result, InstallFailedMessage, translator);
    }

    /// <summary>从主题源按包 ID（= 主题 ID）安装。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="body">包 ID 与选项。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="checker">能力判定。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallFromSourceAsync(HttpContext http, ThemeSourceInstallRequest body, IThemeInstaller installer, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return Problems.BadRequest("ThemePackage.ThePackageIDTheThemeIDIsRequired");
        }

        if (body.Version is { Length: > 0 } version && !SemanticVersion.TryParse(version, out _))
        {
            return Problems.BadRequest("Admin.VersionIsNotAValidSemanticVersion", version);
        }

        var options = new ThemeInstallOptions
        {
            ExpectedSha256 = body.Sha256,
            Force = body.Force,
            Replace = body.Replace,
            Audit = body.Audit,
            Source = body.Source,
            AllowAssembly = await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken),
        };
        var result = await installer.InstallAsync(body.Id.Trim(), string.IsNullOrWhiteSpace(body.Version) ? null : body.Version, options, cancellationToken);
        return await CompleteAsync(http, installer, result, InstallFailedMessage, translator);
    }

    /// <summary>从地址安装（地址指向一个 zip 或 nupkg 静态文件）；地址不合法 400（<c>code</c> 为 <c>url</c>），其余同上传安装。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="body">地址与选项。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="checker">能力判定（带程序集要 <c>site:plugins</c>）。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    private static async Task<IResult> InstallFromUrlAsync(HttpContext http, ThemeUrlInstallRequest body, IThemeInstaller installer, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!Problems.TryPackageUrl(body.Url, out var url))
        {
            return Problems.InvalidPackageUrl("Admin.UrlMustBeAFullAddressStartingWithHttpOr");
        }

        var options = new ThemeInstallOptions
        {
            ExpectedSha256 = body.Sha256,
            Force = body.Force,
            Replace = body.Replace,
            Audit = body.Audit,
            AllowAssembly = await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken),
        };
        var result = await installer.InstallFromUrlAsync(url, options, cancellationToken);
        if (result.Errors.FirstOrDefault(static f => f.Code == "url") is { } invalid)
        {
            return Problems.InvalidPackageUrlDetail(invalid.Message);
        }

        return await CompleteAsync(http, installer, result, InstallFailedMessage, translator);
    }

    private static async Task<IResult> ReplaceAsync(HttpContext http, string pending, IThemeInstaller installer, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var allowAssembly = await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken);
        return await CompleteAsync(http, installer, await installer.ReplaceAsync(pending, allowAssembly, cancellationToken), InstallFailedMessage, translator);
    }

    private static async Task<IResult> DiscardAsync(string pending, IThemeInstaller installer, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await installer.DiscardAsync(pending, cancellationToken) ? Results.NoContent() : Problems.NotFound("ThemeInstallPage.TheOriginalUploadedFileHasExpiredPleaseGoBackAnd");

    /// <summary>删除装进安装根的主题；成功 204（「主题已删除。」）。</summary>
    /// <param name="http">当前请求（<c>?deleteData=true</c>、审计）。</param>
    /// <param name="id">主题 ID。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="themes">主题目录（删之前取名字记审计）。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    private static async Task<IResult> DeleteAsync(HttpContext http, string id, IThemeInstaller installer, IThemeCatalog themes, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var deleteData = string.Equals(ContentEndpoints.Value(http.Request.Query["deleteData"]), "true", StringComparison.OrdinalIgnoreCase);
        var name = themes.Find(id) is { Name: { Length: > 0 } named } ? named : id;
        var version = installer.Installed().FirstOrDefault(i => i.Id == id)?.Version;
        var result = await installer.DeleteAsync(id, deleteData, cancellationToken);
        if (result.Succeeded)
        {
            await PackageAudit.WriteAsync(http, new AuditEntryDraft
            {
                Action = AuditActions.Delete,
                ObjectType = AuditObjectTypes.Theme,
                ObjectId = id,
                ObjectTitle = name,
                Summary = translator["ThemePackage.DeletedTheme", name, version is null ? "" : " " + version, deleteData ? translator["ThemePackage.AlongWithItsSettingsTemplateOverridesAndAreas"] : ""],
                Details = PackageAudit.Details(("version", version), ("deleteData", deleteData ? "true" : null)),
            });
            return Results.NoContent();
        }

        var message = result.Message ?? translator["ThemePackage.CannotDeleteTheme", id];
        return result.Code switch
        {
            "immutable" => Problems.Detail(StatusCodes.Status403Forbidden, "AdminNotice.ImmutableDeploymentMode", message, code: result.Code),
            "not-installed" => Problems.Detail(StatusCodes.Status404NotFound, "Errors.NotFound", message, code: result.Code),
            "bundled" or "other-versions-installed" or "active" or "parent-of-active" or "locked" => Problems.Detail(StatusCodes.Status409Conflict, "Errors.Conflict", message, code: result.Code),
            "cleanup-failed" or "package-store" or "descriptor-store" => Problems.Detail(StatusCodes.Status500InternalServerError, "ThemePackage.CannotDelete", message, code: result.Code),
            _ => Problems.Detail(StatusCodes.Status422UnprocessableEntity, "ThemePackage.CannotDelete", message, code: result.Code),
        };
    }

    private static IResult ListUpdates(IThemeInstaller installer) => Results.Ok(DescribeUpdates(installer.Available));

    private static async Task<IResult> CheckUpdatesAsync(IThemeInstaller installer, CancellationToken cancellationToken) =>
        Results.Ok(DescribeUpdates(await installer.CheckAsync(cancellationToken)));

    /// <summary>从源更新；版本在查询串 <c>?version=</c>，省略为最新稳定版。新版本带程序集时同安装，要 <c>site:plugins</c>（否则 422 <c>assembly-not-allowed</c>）。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="id">主题 ID。</param>
    /// <param name="installer">安装器。</param>
    /// <param name="checker">能力判定（带程序集要 <c>site:plugins</c>）。</param>
    /// <param name="translator">翻译器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    private static async Task<IResult> UpdateAsync(HttpContext http, string id, IThemeInstaller installer, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var version = ContentEndpoints.Value(http.Request.Query["version"]);
        if (version is { Length: > 0 } && !SemanticVersion.TryParse(version, out _))
        {
            return Problems.BadRequest("Admin.VersionIsNotAValidSemanticVersion", version);
        }

        var options = new ThemeInstallOptions { AllowAssembly = await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken) };
        return await CompleteAsync(http, installer, await installer.UpdateAsync(id, version, options, cancellationToken), UpdateFailedMessage, translator);
    }

    private static ThemeUpdatesResponse DescribeUpdates(IReadOnlyList<PluginUpdateInfo> updates) => new([.. updates.Select(DiagnosticsEndpoints.DescribeUpdate)]);

    /// <summary>
    /// 安装结果 → HTTP：新装 201、升级 / 降级 / 重装 200（成功的写审计）；同 ID 已装 409（体里带比较表与 pendingId）；不可变部署 403；
    /// 源里没有、没装、暂存过期 404；上传装的主题没有来源可更新 409；其余失败（审计不过、重建失败）422，体里带发现与 <c>shell</c>。
    /// </summary>
    private static async Task<IResult> CompleteAsync(HttpContext http, IThemeInstaller installer, ThemeInstallResult result, string failure, IStringLocalizer translator)
    {
        var response = Describe(result, failure, translator);
        if (result.Succeeded)
        {
            await AuditAsync(http, installer, result, translator);
            return result.Outcome == ThemeInstallOutcome.Installed ? Results.Json(response, statusCode: StatusCodes.Status201Created) : Results.Ok(response);
        }

        if (result.Outcome == ThemeInstallOutcome.Exists)
        {
            return Results.Json(response, statusCode: StatusCodes.Status409Conflict);
        }

        if (result.Errors.FirstOrDefault(static f => f.Code == "runtime-install-disabled") is { } disabled)
        {
            return Problems.Detail(StatusCodes.Status403Forbidden, "AdminNotice.ImmutableDeploymentMode", disabled.Message);
        }

        if (result.Errors.FirstOrDefault(static f => f.Code is "not-found" or "source" or "not-installed" or "pending-expired") is { } missing)
        {
            return Problems.NotFoundDetail(missing.Message);
        }

        if (result.Errors.FirstOrDefault(static f => f.Code is "no-source" or "replace-changed") is { } conflict)
        {
            return Problems.ConflictDetail(conflict.Message, conflict.Code);
        }

        if (result.Errors.FirstOrDefault(static f => f.Code == "package-store") is { } storeError)
        {
            return Problems.Detail(StatusCodes.Status500InternalServerError, failure, storeError.Message, code: storeError.Code);
        }

        return Results.Json(response, statusCode: StatusCodes.Status422UnprocessableEntity);
    }

    private static ThemeInstallResponse Describe(ThemeInstallResult result, string failure, IStringLocalizer translator) => new(
        result.Succeeded,
        result.Outcome switch
        {
            ThemeInstallOutcome.Installed => "installed",
            ThemeInstallOutcome.Updated => "updated",
            ThemeInstallOutcome.Downgraded => "downgraded",
            ThemeInstallOutcome.Reinstalled => "reinstalled",
            ThemeInstallOutcome.Exists => "exists",
            _ => "failed",
        },
        result.Outcome switch
        {
            ThemeInstallOutcome.Installed or ThemeInstallOutcome.Reinstalled => translator.Translate(InstalledMessage),
            ThemeInstallOutcome.Updated => translator["ThemeInstallPage.TheThemeWasUpgradedSuccessfully"],
            ThemeInstallOutcome.Downgraded => translator["ThemeInstallPage.TheThemeWasDowngradedSuccessfully"],
            ThemeInstallOutcome.Exists => translator["ThemeInstallPage.ThisThemeIsAlreadyInstalled"],
            _ => translator.Translate(failure),
        },
        result.Id,
        result.Version?.ToNormalizedString(),
        result.Sha256,
        result.Signature is { } signature ? new PluginSignatureResponse(signature.Subject, signature.Fingerprint, signature.Timestamp, signature.Trusted, signature.ChainValid) : null,
        [.. result.Findings.Select(static f => new PluginFindingResponse(f.Severity.ToString().ToLowerInvariant(), f.Code, f.Message))],
        DescribeHeader(result.Uploaded),
        DescribeHeader(result.Current),
        result.PendingId,
        result.CanReplace,
        result.Shell is { } shell ? DescribeShell(shell) : null);

    private static ThemePackageHeaderResponse? DescribeHeader(ThemePackageHeader? header) => header is null
        ? null
        : new ThemePackageHeaderResponse(header.Id, header.Name, header.Version, header.Author, header.Parent, header.RequiresNetPress, header.RequiresPlugins, header.HasAssembly);

    /// <summary>成功的安装、替换、更新记一条：新装为 <c>install</c>，升级 / 降级 / 重装为 <c>update</c>；来源取装好后的 <c>install.json</c>。</summary>
    private static async Task AuditAsync(HttpContext http, IThemeInstaller installer, ThemeInstallResult result, IStringLocalizer translator)
    {
        if (result.Id is not { } id)
        {
            return;
        }

        var name = result.Uploaded is { Name: { Length: > 0 } named } ? named : id;
        var version = result.Version?.ToNormalizedString() ?? string.Empty;
        var from = result.Outcome == ThemeInstallOutcome.Installed ? string.Empty : result.Current?.Version ?? string.Empty;
        var source = installer.Installed().FirstOrDefault(i => i.Id == id)?.Source;
        var summary = result.Outcome switch
        {
            ThemeInstallOutcome.Installed => translator["ThemePackage.InstalledTheme", name, version],
            ThemeInstallOutcome.Updated => translator["ThemePackage.UpgradedTheme", name, from, version],
            ThemeInstallOutcome.Downgraded => translator["ThemePackage.DowngradedTheme", name, from, version],
            _ => translator["ThemePackage.ReinstalledTheme", name, version],
        };
        await PackageAudit.WriteAsync(http, new AuditEntryDraft
        {
            Action = result.Outcome == ThemeInstallOutcome.Installed ? AuditActions.Install : AuditActions.Update,
            ObjectType = AuditObjectTypes.Theme,
            ObjectId = id,
            ObjectTitle = name,
            Summary = source is null ? summary : translator["ThemePackage.Source", summary, source],
            Details = PackageAudit.Details(("version", version), ("from", from), ("sha256", result.Sha256), ("source", source), ("outcome", result.Outcome.ToString().ToLowerInvariant())),
        });
    }
}
