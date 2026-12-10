using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Audit;
using NetPress.Kernel;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Themes;
using NetPress.Localization;
using NetPress.Plugins;
using NetPress.Themes;
using NetPress.UI;
using NetPress.Users;
using NuGet.Versioning;

namespace NetPress.Admin.Services;

/// <summary>主题批量升级的一行结果。保留选择时的 ID 与目标版本，失败时附上该主题的原因。</summary>
public sealed record ThemeBatchUpdateItem(string Selection, string? Error);

/// <summary>这次装的包从哪来（决定结果页的标题与步骤行）。</summary>
public enum ThemeInstallSource
{
    /// <summary>上传（update.php?action=upload-theme）。</summary>
    Upload,

    /// <summary>从主题源按包 ID 装（update.php?action=install-theme）。</summary>
    Source,

    /// <summary>「使用上传的版本替换已安装版本」（同上传，带 overwrite）。</summary>
    Replace,

    /// <summary>从地址安装（地址指向一个 zip / nupkg 静态文件；同上传，只是包由服务器去下载）。</summary>
    Url,
}

/// <summary>安装主题页几种装法共用的选项（WordPress 的上传表单只有一个文件框；NetPress 同插件页多给「强制安装」与期望哈希）。</summary>
public sealed class ThemeInstallInput
{
    /// <summary>包 ID（= 主题 ID）；上传与从地址安装时为空。</summary>
    public string Id { get; set; } = "";

    /// <summary>从地址安装时包文件的地址；别的装法为空。</summary>
    public string Url { get; set; } = "";

    /// <summary>版本；空为最新稳定版。</summary>
    public string Version { get; set; } = "";

    /// <summary>只在这个源里找；空为全部源。</summary>
    public string Source { get; set; } = "";

    /// <summary>期望的包 SHA-256；空为不比对。</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>越过审计里能越过的错误。</summary>
    public bool Force { get; set; }

    /// <summary>从表单读（复选框没勾就不提交）。</summary>
    /// <param name="form">表单。</param>
    /// <returns>选项。</returns>
    public static ThemeInstallInput Read(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return new ThemeInstallInput
        {
            Id = form["id"].ToString().Trim(),
            Url = form["url"].ToString().Trim(),
            Version = form["version"].ToString().Trim(),
            Source = form["source"].ToString().Trim(),
            Sha256 = form["sha256"].ToString().Trim(),
            Force = form["force"].Count > 0 && form["force"][^1] is not (null or "" or "0" or "false"),
        };
    }
}

/// <summary>比较表的一行（WordPress <c>table.update-from-upload-comparison</c>）：两边不同（版本行是降级时）右列标红。</summary>
/// <param name="Label">左列（<c>td.name-label</c>）。</param>
/// <param name="Installed">已安装的值；空为「-」。</param>
/// <param name="Uploaded">上传的值；空为「-」。</param>
/// <param name="Warning">右列标红（<c>td.warning</c>）。</param>
public sealed record ThemeComparisonRow(string Label, string Installed, string Uploaded, bool Warning);

/// <summary>一次安装（上传、从源、替换）的结果页要的东西（照 update.php 的升级器输出）。</summary>
public sealed class ThemeInstallView
{
    /// <summary>翻译器（服务组装时给；结果页的几处文案经它取）。</summary>
    public IStringLocalizer Translator { get; init; } = null!;

    /// <summary>从哪来。</summary>
    public ThemeInstallSource Source { get; init; }

    /// <summary>上传的文件名（标题里用）；从地址安装时是地址的最后一段。</summary>
    public string? FileName { get; init; }

    /// <summary>从源装时的包 ID 与源名。</summary>
    public ThemeInstallInput Input { get; init; } = new();

    /// <summary>安装器的结果；没走到安装器（没选文件、扩展名不对）为 <see langword="null"/>。</summary>
    public ThemeInstallResult? Result { get; init; }

    /// <summary>没走到安装器的原因（「请选择一个文件」）。</summary>
    public string? Error { get; init; }

    /// <summary>不能在运行时装（不可变部署或没有安装根）：页面只出提示并给 403。</summary>
    public bool Blocked { get; init; }

    /// <summary>装上了（含升级、降级、同版本重装）。</summary>
    public bool Succeeded => Result?.Succeeded == true;

    /// <summary>同 ID 已装：出比较表。</summary>
    public bool Exists => Result?.Outcome == ThemeInstallOutcome.Exists;

    /// <summary>暂存的包过期了（「原上传文件已过期。请返回并重新上传该文件。」）。</summary>
    public bool Expired => Result?.Findings.Any(static f => f.Code == "pending-expired") == true;

    /// <summary>上传的比装着的旧（降级）。</summary>
    public bool Downgrade =>
        Result is { Current: { } current, Uploaded: { } uploaded }
        && SemanticVersion.TryParse(current.Version, out var installed) && SemanticVersion.TryParse(uploaded.Version, out var incoming) && incoming < installed;

    /// <summary>主题 ID（结果里有就用结果的）。</summary>
    public string? ThemeId => Result?.Id ?? (Input.Id.Length > 0 ? Input.Id : null);

    /// <summary>主题名称。</summary>
    public string ThemeName => Result?.Uploaded?.Name ?? ThemeId ?? "";

    /// <summary>结果页的标题（WordPress 升级器皮肤的 h1）；从地址安装同从源装（「正在安装主题：」），读不出清单时用地址的最后一段。</summary>
    public string Heading => Source switch
    {
        ThemeInstallSource.Source => Translator["ThemeInstall.InstallingTheTheme", Join(Result?.Uploaded?.Name ?? Input.Id, Result?.Uploaded?.Version ?? Input.Version)].Value,
        ThemeInstallSource.Url => Translator["ThemeInstall.InstallingTheTheme", Join(Result?.Uploaded?.Name ?? FileName, Result?.Uploaded?.Version)].Value,
        _ => Translator["ThemeInstall.InstallingTheThemeYouUploaded", (FileName) ?? string.Empty].Value,
    };

    /// <summary>错误级的发现（「已存在」那条不算：它由比较表表达）。</summary>
    public IReadOnlyList<PluginAuditFinding> Errors => Result is null ? [] : [.. Result.Errors.Where(static f => f.Code != "exists")];

    /// <summary>比较表（<see cref="Exists"/> 时）。父主题、必需插件两边都没有时不出那一行（同 WordPress 的父主题行）。</summary>
    public IReadOnlyList<ThemeComparisonRow> Comparison
    {
        get
        {
            if (Result is not { Current: { } current, Uploaded: { } uploaded })
            {
                return [];
            }

            var rows = new List<ThemeComparisonRow>
            {
                Row(Translator["ThemeInstall.ThemeName"].Value, current.Name, uploaded.Name),
                new(Translator["PluginDetailPage.Version"].Value, Dash(current.Version), Dash(uploaded.Version), Downgrade),
                Row(Translator["Rows.Author"].Value, current.Author, uploaded.Author),
                Row(Translator["ThemeInstall.RequiredNetPressVersion"].Value, current.RequiresNetPress, uploaded.RequiresNetPress),
            };

            if (current.Parent is { Length: > 0 } || uploaded.Parent is { Length: > 0 })
            {
                // 上传的父主题不在：值后面加「（未找到）」并标红（WordPress 的 $is_invalid_parent）
                var parentMissing = Result.Findings.Any(static f => f.Code == "parent-missing");
                var value = parentMissing && uploaded.Parent is { Length: > 0 } ? Translator["ThemeInstall.NotFound", Dash(uploaded.Parent)].Value : Dash(uploaded.Parent);
                rows.Add(new ThemeComparisonRow(Translator["TemplateEditor.ParentTheme"].Value, Dash(current.Parent), value, parentMissing || !string.Equals(current.Parent, uploaded.Parent, StringComparison.Ordinal)));
            }

            if (current.RequiresPlugins.Count > 0 || uploaded.RequiresPlugins.Count > 0)
            {
                rows.Add(Row(Translator["ThemeInstall.RequiredPlugins"].Value, Plugins(current.RequiresPlugins, Translator), Plugins(uploaded.RequiresPlugins, Translator)));
            }

            rows.Add(Row(Translator["ThemeInstall.Assembly"].Value, current.HasAssembly ? Translator["ThemeInstall.Yes"].Value : null, uploaded.HasAssembly ? Translator["ThemeInstall.Yes"].Value : null));
            return rows;
        }
    }

    /// <summary>不给替换时的原因（「主题无法更新，原因如下：」下面的列表）。宿主版本不满足照 WordPress 的说法重写。</summary>
    public IReadOnlyList<string> BlockedReasons
    {
        get
        {
            if (Result is null || Result.CanReplace)
            {
                return [];
            }

            var reasons = new List<string>();
            var required = Result.Uploaded?.RequiresNetPress;
            if (required is { Length: > 0 } && VersionConstraint.TryParse(required, out var range) && !VersionConstraint.Satisfies(range, NetPressVersion.Current))
            {
                reasons.Add(Translator["ThemeInstall.TheCurrentNetPressVersionIsButTheUploadedThemeRequires", NetPressVersion.Current.ToNormalizedString(), required].Value);
            }

            reasons.AddRange(Errors.Where(static f => f.Code != "host-version").Select(static f => f.Message));
            return [.. reasons.Distinct(StringComparer.Ordinal)];
        }
    }

    private static ThemeComparisonRow Row(string label, string? installed, string? uploaded)
    {
        var left = Dash(installed);
        var right = Dash(uploaded);
        return new ThemeComparisonRow(label, left, right, !string.Equals(left, right, StringComparison.Ordinal));
    }

    private static string Dash(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    private static string Join(string? name, string? version) => string.Join(' ', new[] { name, version }.Where(static s => !string.IsNullOrEmpty(s)));

    private static string? Plugins(IReadOnlyDictionary<string, string> plugins, IStringLocalizer translator) =>
        plugins.Count == 0 ? null : string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), plugins.OrderBy(static p => p.Key, StringComparer.Ordinal).Select(p => p.Value is { Length: > 0 } and not "*" ? translator["Supports.Label", p.Key, p.Value].Value : p.Key));
}

/// <summary>
/// 安装主题页（theme-install.php / update.php）与主题动作端点共用的后台逻辑：在主题源里搜包、上传、按 ID 或从地址安装、替换或丢掉暂存的包、
/// 删除、从源更新，把 <see cref="IThemeInstaller"/> 的结果整理成页面要的东西，做完写审计日志（安装 / 升级 / 降级 / 删除）。
/// 带程序集的包等于在站点上执行代码，所以另外要 <c>site:plugins</c>（<see cref="ThemeInstallOptions.AllowAssembly"/>）。请求作用域。
/// </summary>
/// <param name="installer">主题安装器。</param>
/// <param name="themes">主题目录。</param>
/// <param name="options">插件选项（主题源、不可变部署与插件共用）。</param>
/// <param name="admin">后台上下文。</param>
/// <param name="audit">审计记录。</param>
/// <param name="translator">翻译器。</param>
public sealed class ThemeInstallService(IThemeInstaller installer, IThemeCatalog themes, IOptions<PluginOptions> options, AdminContext admin, AdminAuditTrail audit, IStringLocalizer translator)
{
    /// <summary>暂存的包在页面上多久后算过期（WordPress common.js 在 119 分钟后藏起替换按钮；安装器两小时后删掉暂存）。</summary>
    public static readonly TimeSpan PendingShownFor = TimeSpan.FromMinutes(119);

    /// <summary>能在运行时装（安装根有值、没开不可变部署）。</summary>
    public bool CanInstall => installer.CanInstall;

    /// <summary>不可变部署模式。</summary>
    public bool Immutable => !options.Value.AllowRuntimeInstall;

    /// <summary>配了主题源。</summary>
    public bool HasSources => options.Value.Sources.Count > 0;

    /// <summary>筛选条左边的源：「全部源」加每个源。</summary>
    /// <returns>选项。</returns>
    public IReadOnlyList<NpOption> Sources() =>
        [new NpOption("", translator["PluginInstall.AllSources"].Value), .. options.Value.Sources.Select(static s => new NpOption(s.Name, s.Name))];

    /// <summary>在主题源里搜（只出主题包）；给了源名只留这个源的。</summary>
    /// <param name="query">关键词。</param>
    /// <param name="source">源名；空为全部。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包。</returns>
    public async Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, string? source, CancellationToken cancellationToken)
    {
        if (!HasSources)
        {
            return [];
        }

        var packages = await installer.SearchAsync(query ?? "", 24, cancellationToken);
        return source is { Length: > 0 } ? [.. packages.Where(p => string.Equals(p.Source, source, StringComparison.Ordinal))] : packages;
    }

    /// <summary>目录里这个 ID 的主题的版本（随部署的也算）；没有为 <see langword="null"/>。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>版本。</returns>
    public string? InstalledVersion(string id) => themes.Find(id)?.Version;

    /// <summary>当前站点在用的主题。</summary>
    public string? ActiveTheme => admin.Descriptor.Theme;

    /// <summary>装一个上传的包（WordPress 只收 .zip；NetPress 也收主题源用的 .nupkg）。</summary>
    /// <param name="file">上传的文件。</param>
    /// <param name="input">选项。</param>
    /// <param name="cancellationToken">取消令牌（不传给安装器：开始换上就得做完）。</param>
    /// <returns>结果页。</returns>
    public async Task<ThemeInstallView> UploadAsync(IFormFile? file, ThemeInstallInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var fileName = file is null ? "" : Path.GetFileName(file.FileName);
        if (!installer.CanInstall)
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Upload, FileName = fileName, Input = input, Blocked = true };
        }

        if (file is null || file.Length == 0)
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Upload, FileName = fileName, Input = input, Error = translator["ThemeInstall.PleaseChooseAFile"].Value };
        }

        var extension = Path.GetExtension(fileName);
        if (!string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase) && !string.Equals(extension, ".nupkg", StringComparison.OrdinalIgnoreCase))
        {
            // WordPress：「只能上传 .zip 压缩文件。」；NetPress 也收 .nupkg
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Upload, FileName = fileName, Input = input, Error = translator["ThemeInstall.OnlyZipOrNupkgArchivesCanBeUploaded"].Value };
        }

        var install = await OptionsAsync(input, cancellationToken);
        ThemeInstallResult result;
        await using (var stream = file.OpenReadStream())
        {
            result = await installer.InstallAsync(stream, install, CancellationToken.None);
        }

        await AuditAsync(result, "上传 " + fileName); // i18n: ignore（写进审计表的来源，按写入时的原文存）
        return Complete(new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Upload, FileName = fileName, Input = input, Result = result });
    }

    /// <summary>从主题源按包 ID（= 主题 ID）装。</summary>
    /// <param name="input">选项（<see cref="ThemeInstallInput.Id"/> 必填）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    public async Task<ThemeInstallView> InstallFromSourceAsync(ThemeInstallInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!installer.CanInstall)
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Source, Input = input, Blocked = true };
        }

        if (input.Id.Length == 0)
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Source, Input = input, Error = translator["ThemeInstall.NoThemeWasSpecified"].Value };
        }

        var install = await OptionsAsync(input, cancellationToken);
        var result = await installer.InstallAsync(input.Id, Trimmed(input.Version), install, CancellationToken.None);
        await AuditAsync(result, input.Source.Length > 0 ? "主题源 " + input.Source : "主题源"); // i18n: ignore（写进审计表的来源，按写入时的原文存）
        return Complete(new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Source, Input = input, Result = result });
    }

    /// <summary>从地址安装（地址指向一个 zip / nupkg 静态文件，由服务器下载；缺省不从本机与内网地址下载）。</summary>
    /// <param name="input">选项（<see cref="ThemeInstallInput.Url"/> 必填）。</param>
    /// <param name="cancellationToken">取消令牌（不传给安装器：开始换上就得做完）。</param>
    /// <returns>结果页。</returns>
    public async Task<ThemeInstallView> InstallFromUrlAsync(ThemeInstallInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!installer.CanInstall)
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Url, Input = input, Blocked = true };
        }

        if (input.Url.Length == 0)
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Url, Input = input, Error = translator["ThemeInstall.PleaseEnterTheURLOfTheThemePackage"].Value };
        }

        if (!Uri.TryCreate(input.Url, UriKind.Absolute, out var url))
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Url, Input = input, Error = translator["PluginInstall.TheURLIsNotValidOnlyFullURLsStartingWith"].Value };
        }

        // 页面与审计里只出去掉用户信息的地址
        input.Url = PackagePipeline.UrlSource(url);
        var fileName = Path.GetFileName(url.AbsolutePath) is { Length: > 0 } last ? Uri.UnescapeDataString(last) : input.Url;
        var install = await OptionsAsync(input, cancellationToken);
        var result = await installer.InstallFromUrlAsync(url, install, CancellationToken.None);
        await AuditAsync(result, "地址 " + input.Url); // i18n: ignore（写进审计表的来源，按写入时的原文存）
        return Complete(new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Url, FileName = fileName, Input = input, Result = result });
    }

    /// <summary>用暂存的包替换已装的同 ID 主题（「使用上传的版本替换已安装版本」）。</summary>
    /// <param name="pendingId">暂存 ID。</param>
    /// <param name="fileName">当初上传的文件名（标题里用）。</param>
    /// <returns>结果页。</returns>
    public async Task<ThemeInstallView> ReplaceAsync(string pendingId, string? fileName)
    {
        if (!installer.CanInstall)
        {
            return new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Replace, FileName = fileName, Blocked = true };
        }

        var allowAssembly = await admin.HasAsync(Capabilities.SitePlugins, CancellationToken.None);
        var result = string.IsNullOrWhiteSpace(pendingId)
            ? new ThemeInstallResult(false, ThemeInstallOutcome.Failed, null, null, null, null, null, [new PluginAuditFinding(PluginAuditSeverity.Error, "pending-expired", translator["ThemeInstallPage.TheOriginalUploadedFileHasExpiredPleaseGoBackAnd"].Value)])
            : await installer.ReplaceAsync(pendingId.Trim(), allowAssembly, CancellationToken.None);
        await AuditAsync(result, "上传 " + fileName); // i18n: ignore（写进审计表的来源，按写入时的原文存）
        return Complete(new ThemeInstallView { Translator = translator, Source = ThemeInstallSource.Replace, FileName = fileName, Result = result });
    }

    /// <summary>丢掉暂存的包（「取消并返回」）。</summary>
    /// <param name="pendingId">暂存 ID。</param>
    /// <returns>存在并已删除。</returns>
    public Task<bool> DiscardAsync(string pendingId) =>
        string.IsNullOrWhiteSpace(pendingId) ? Task.FromResult(false) : installer.DiscardAsync(pendingId.Trim(), CancellationToken.None);

    /// <summary>删除装进安装根的主题（只删文件；<paramref name="deleteData"/> 时连设置、模板覆盖、区域一起删）。</summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="deleteData">连数据一起删。</param>
    /// <returns>结果。</returns>
    public async Task<PluginUninstallResult> DeleteAsync(string id, bool deleteData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var name = themes.Find(id)?.Name is { Length: > 0 } found ? found : id;
        var result = await installer.DeleteAsync(id, deleteData, CancellationToken.None);
        if (result.Succeeded)
        {
            await audit.WriteAsync(new AuditEntryDraft
            {
                Action = AuditActions.Delete,
                ObjectType = AuditObjectTypes.Theme,
                ObjectId = id,
                ObjectTitle = name,
                Summary = deleteData ? "删除主题（连同设置、模板覆盖与区域）" : "删除主题", // i18n: ignore（写进审计表的记录，按写入时的原文存）
            });
        }

        return result;
    }

    /// <summary>从源更新到最新版（主题卡片与详情浮层的「立即更新」）；新版本带程序集时同安装，要 <c>site:plugins</c>。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>结果。</returns>
    public Task<ThemeInstallResult> UpdateAsync(string id) => UpdateAsync(id, null);

    /// <summary>检查已安装主题的更新。候选来自配置的主题源。</summary>
    public Task<IReadOnlyList<PluginUpdateInfo>> CheckUpdatesAsync(CancellationToken cancellationToken) =>
        installer.CheckAsync(cancellationToken);

    /// <summary>处理表单中选择的 id@version，逐项返回结果。已变化或不再可用的条目由用户重新选择。</summary>
    public async Task<IReadOnlyList<ThemeBatchUpdateItem>> UpdateSelectedAsync(IEnumerable<string> selected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (!CanInstall || !await admin.HasAsync(Capabilities.SiteThemes, cancellationToken))
        {
            throw new UnauthorizedAccessException();
        }

        var candidates = (await CheckUpdatesAsync(cancellationToken)).ToDictionary(static u => $"{u.Id}@{u.Latest.ToNormalizedString()}", StringComparer.Ordinal);
        var results = new List<ThemeBatchUpdateItem>();
        foreach (var key in selected.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!candidates.TryGetValue(key, out var update))
            {
                results.Add(new(key, translator["ThemeBatch.UpdateChanged"].Value));
                continue;
            }

            try
            {
                var result = await UpdateAsync(update.Id, update);
                results.Add(new(key, UpdateFailure(translator, result)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
            {
                results.Add(new(key, translator["Errors.UpdateFailedWithReason", ex.Message].Value));
            }
        }

        return results;
    }

    private async Task<ThemeInstallResult> UpdateAsync(string id, PluginUpdateInfo? update)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var options = new ThemeInstallOptions
        {
            AllowAssembly = await admin.HasAsync(Capabilities.SitePlugins, CancellationToken.None),
            UpgradeTarget = update?.Latest,
            Source = update?.Source,
        };
        var result = await installer.UpdateAsync(id, null, options, CancellationToken.None);
        await AuditAsync(result, "主题源"); // i18n: ignore（写进审计表的来源，按写入时的原文存）
        return result;
    }

    /// <summary>删除失败的说法（WordPress 的原句优先）。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="result">结果。</param>
    /// <returns>一句话。</returns>
    public static string DeleteFailure(IStringLocalizer translator, PluginUninstallResult result)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(result);
        return result.Code switch
        {
            "immutable" => translator["ThemeInstall.SorryYouAreNotAllowedToDeleteThemesOnThis"].Value,
            "not-installed" => translator["ThemeInstall.TheRequestedThemeDoesNotExist"].Value,
            "parent-of-active" => translator["ThemeInstall.YouCannotDeleteAThemeThatHasAnActiveChild"].Value,
            _ => Sentence(translator, result.Message ?? translator["ThemeInstall.TheThemeCouldNotBeDeleted"].Value),
        };
    }

    /// <summary>更新失败的说法：已是最新、不能在运行时更新，否则第一条错误。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="result">结果。</param>
    /// <returns>一句话；成功为 <see langword="null"/>。</returns>
    public static string? UpdateFailure(IStringLocalizer translator, ThemeInstallResult result)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Succeeded)
        {
            return result.Outcome == ThemeInstallOutcome.Reinstalled ? translator["ThemeInstall.TheThemeIsAlreadyUpToDate"].Value : null;
        }

        if (result.Findings.Any(static f => f.Code is "runtime-install-disabled" or "install-directory"))
        {
            return translator["ThemeInstall.SorryYouAreNotAllowedToUpdateThemesOnThis"].Value;
        }

        if (result.Findings.Any(static f => f.Code is "not-newer" or "update-changed"))
        {
            return translator["ThemeBatch.UpdateChanged"].Value;
        }

        return result.Errors.LastOrDefault() is { } error ? Sentence(translator, error.Message) : translator["ThemeInstallPage.TheThemeCouldNotBeUpgraded"].Value;
    }

    /// <summary>「强制安装」越不过的错误：签名、哈希、保留 ID、已存在、带程序集但没有插件权限（安装器的 NotForceable），以及包结构、取包（含从地址下载）、换上这些根本没走到审计的。</summary>
    private static readonly HashSet<string> NotForceable = new(StringComparer.Ordinal)
    {
        "signature", "hash", "reserved-id", "exists", "assembly-not-allowed", "layout", "manifest", "too-large", "locked", "source", "not-found",
        "pending-expired", "replace-changed", "package-store", "unmet", "build-failed", "runtime-install-disabled", "install-directory", "no-source", "not-installed",
        "url", "private-address", "download",
    };

    /// <summary>这条错误能不能被「强制安装」越过（宿主版本、包与清单不一致、程序集的 SDK 版本、漏洞库这类审计结论）。</summary>
    /// <param name="code">发现代码。</param>
    /// <returns>能越过为 <see langword="true"/>。</returns>
    public static bool IsForceable(string code) => !NotForceable.Contains(code);

    /// <summary>审计发现表「能否强制」一列。</summary>
    /// <param name="finding">发现。</param>
    /// <returns>文字。</returns>
    public static string ForceLabel(PluginAuditFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return finding.Severity != PluginAuditSeverity.Error ? I18n.Mark("PluginInstall.DoesNotBlockInstallation") : IsForceable(finding.Code) ? I18n.Mark("PluginInstall.CanBeForced") : I18n.Mark("PluginInstall.CannotBeForced");
    }

    /// <summary>补句号（安装器有的说法不带标点）。</summary>
    /// <param name="translator">翻译器（句号按语言出）。</param>
    /// <param name="text">一句话。</param>
    /// <returns>带句末标点的。</returns>
    public static string Sentence(IStringLocalizer translator, string text)
    {
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimEnd();
        const string Terminators = "。！？.!?）)"; // i18n: ignore（句末标点表，不是文案）
        return trimmed.Length == 0 || Terminators.Contains(trimmed[^1], StringComparison.Ordinal) ? trimmed : trimmed + translator["PluginsPage.Label"].Value;
    }

    /// <summary>不能在运行时装（安装器的前置检查挡住了）的结果。</summary>
    private static ThemeInstallView Complete(ThemeInstallView view) =>
        view.Result?.Findings.Any(static f => f.Code is "runtime-install-disabled" or "install-directory") == true
            ? new ThemeInstallView { Translator = view.Translator, Source = view.Source, FileName = view.FileName, Input = view.Input, Blocked = true }
            : view;

    private async Task<ThemeInstallOptions> OptionsAsync(ThemeInstallInput input, CancellationToken cancellationToken) => new()
    {
        ExpectedSha256 = Trimmed(input.Sha256),
        Force = input.Force,
        Source = Trimmed(input.Source),
        // 带程序集等于执行代码：没有管理插件的权限就不让装（安装器给 assembly-not-allowed，强制也越不过）
        AllowAssembly = await admin.HasAsync(Capabilities.SitePlugins, cancellationToken),
    };

    /// <summary>装上、升级、降级各记一条（同版本重装也记一条安装）。</summary>
    private Task AuditAsync(ThemeInstallResult result, string origin)
    {
        if (!result.Succeeded || result.Id is not { } id)
        {
            return Task.CompletedTask;
        }

        var version = result.Version?.ToNormalizedString() ?? result.Uploaded?.Version ?? "";
        var from = result.Current?.Version;
        var (action, summary) = result.Outcome switch
        {
            ThemeInstallOutcome.Updated => (AuditActions.Update, $"升级：{from} → {version}（{origin}）"), // i18n: ignore（写进审计表的记录，按写入时的原文存）
            ThemeInstallOutcome.Downgraded => (AuditActions.Update, $"降级：{from} → {version}（{origin}）"), // i18n: ignore（同上）
            _ => (AuditActions.Install, $"安装 {version}（{origin}）"), // i18n: ignore（同上）
        };
        var details = new JsonObject
        {
            ["version"] = version,
            ["previous"] = from,
            ["sha256"] = result.Sha256,
            ["outcome"] = result.Outcome.ToString().ToLowerInvariant(),
        };
        using var document = JsonDocument.Parse(details.ToJsonString());
        return audit.WriteAsync(new AuditEntryDraft
        {
            Action = action,
            ObjectType = AuditObjectTypes.Theme,
            ObjectId = id,
            ObjectTitle = result.Uploaded?.Name ?? id,
            Summary = summary,
            Details = document.RootElement.Clone(),
        });
    }

    private static string? Trimmed(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : null;
}

/// <summary>插件动作写审计用的说法（安装、卸载）。</summary>
internal static class PluginAudit
{
    /// <summary>装上一个插件包。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="source">来源：<c>upload</c> 为上传，源名，地址（从地址安装），或 <see langword="null"/>（依次试全部源）。</param>
    /// <param name="sha256">包哈希。</param>
    /// <returns>记录。</returns>
    public static AuditEntryDraft Installed(string id, string? version, string? source, string? sha256)
    {
        var details = new JsonObject { ["version"] = version, ["source"] = source, ["sha256"] = sha256 };
        using var document = JsonDocument.Parse(details.ToJsonString());
        var origin = source switch
        {
            PackagePipeline.UploadSource => "上传", // i18n: ignore（写进审计表的来源，按写入时的原文存）
            null => "插件源", // i18n: ignore（同上）
            _ when PackagePipeline.IsUrlSource(source) => "地址 " + source, // i18n: ignore（同上）
            _ => "插件源 " + source, // i18n: ignore（同上）
        };
        return new AuditEntryDraft
        {
            Action = AuditActions.Install,
            ObjectType = AuditObjectTypes.Plugin,
            ObjectId = id,
            ObjectTitle = id,
            Summary = string.Create(CultureInfo.InvariantCulture, $"安装 {version}（{origin}）"), // i18n: ignore（写进审计表的记录，按写入时的原文存）
            Details = document.RootElement.Clone(),
        };
    }

    /// <summary>卸载一个插件（全部版本或某个版本）。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="name">显示名。</param>
    /// <param name="version">只卸这个版本；全部为 <see langword="null"/>。</param>
    /// <param name="deleteData">连数据一起删。</param>
    /// <param name="warning">仅删包模式下卸载回调失败等非致命告警。</param>
    /// <returns>记录。</returns>
    public static AuditEntryDraft Uninstalled(string id, string name, string? version, bool deleteData, string? warning = null)
    {
        JsonElement? details = null;
        if (warning is { Length: > 0 })
        {
            var payload = new JsonObject { ["warning"] = warning };
            using var document = JsonDocument.Parse(payload.ToJsonString());
            details = document.RootElement.Clone();
        }

        return new AuditEntryDraft
        {
            Action = AuditActions.Uninstall,
            ObjectType = AuditObjectTypes.Plugin,
            ObjectId = id,
            ObjectTitle = name,
            Summary = (version is null ? "卸载全部版本" : "卸载 " + version) + (deleteData ? "，连同数据" : ""), // i18n: ignore（写进审计表的记录，按写入时的原文存）
            Details = details,
        };
    }
}
