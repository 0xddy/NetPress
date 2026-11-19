using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Audit;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Settings;
using NetPress.Transfer;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>导入页第一步（上传完）的数据：文件已暂存，列出作者让人分配。</summary>
public sealed record ImportUploadView(string Token, string FileName, WxrInspection Inspection, IReadOnlyList<NpOption> Users, string DefaultRoleLabel);

/// <summary>导入页第二步（跑完）的数据。</summary>
public sealed record ImportRunView(WxrImportReport Report);

/// <summary>导出页的数据：分类目录、作者、可导的自定义类型。</summary>
public sealed record ExportPageView(IReadOnlyList<NpOption> Categories, IReadOnlyList<NpOption> Authors, IReadOnlyList<ContentTypeDefinition> CustomTypes, bool HasPosts, bool HasPages, bool HasMedia);

/// <summary>
/// 后台「工具 → 导入 / 导出」页的组装（照 WordPress 导入器 wordpress-importer 的三步与 export.php）：上传的 WXR 先暂存在临时目录（随机令牌命名，两小时后过期），
/// 第一步看一眼作者让人分配，第二步按分配跑 <see cref="IWxrImporter"/>，结果与问题列回页面；导出页只列筛选项，下载本身走 REST。请求作用域。
/// </summary>
public sealed class TransferService(IUserDirectory users, IRoleDirectory roles, ITermStore terms, IContentTypeRegistry types, AdminContext admin, AdminAuditTrail audit, TimeProvider time, ILogger<TransferService> logger, IStringLocalizer translator, IGeneralSettings? general = null, IWxrImporter? importer = null)
{
    /// <summary>「站点没有装导入导出子系统」。</summary>
    private string NotInstalled => translator["Transfer.ThisSiteDoesNotHaveTheImportExportSubsystemInstalled"].Value;

    /// <summary>暂存的 WXR 保留多久（WordPress 的附件也是导入完就删，这里给没走完的两小时）。</summary>
    public static readonly TimeSpan PendingFor = TimeSpan.FromHours(2);

    /// <summary>表单字段：暂存令牌。</summary>
    public const string TokenField = "import_id";

    /// <summary>表单字段：上传的文件（同 WordPress 的 <c>name="import"</c>）。</summary>
    public const string FileField = "import";

    /// <summary>表单字段：「下载并导入文件附件」。</summary>
    public const string FetchField = "fetch_attachments";

    private static string Directory => Path.Combine(Path.GetTempPath(), "netpress-imports");

    /// <summary>第一步：收文件、暂存、看作者。</summary>
    /// <param name="file">上传的文件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>视图；文件不对时 <c>Error</c> 有话。</returns>
    public async Task<(ImportUploadView? View, string? Error)> UploadAsync(IFormFile? file, CancellationToken cancellationToken = default)
    {
        if (importer is null)
        {
            return (null, NotInstalled);
        }

        if (file is null || file.Length == 0)
        {
            return (null, translator["Transfer.PleaseChooseAWXRXmlFileBeforeUploading"].Value);
        }

        Cleanup();
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(token);
        await using (var target = File.Create(path))
        {
            await file.CopyToAsync(target, cancellationToken);
        }

        WxrInspection inspection;
        try
        {
            await using var stream = File.OpenRead(path);
            inspection = await importer.InspectAsync(stream, cancellationToken);
        }
        catch (WxrFormatException ex)
        {
            TryDelete(path);
            return (null, translator["Transfer.TheFileIsNotAValidWXRFile", ex.Message].Value);
        }

        var defaultRole = general is null ? CoreRoles.Subscriber : (await general.GetAsync(cancellationToken)).DefaultRole;
        var roleLabel = (await roles.FindAsync(defaultRole, cancellationToken))?.Label ?? defaultRole;
        return (new ImportUploadView(token, Path.GetFileName(file.FileName), inspection, await UserOptionsAsync(cancellationToken), roleLabel), null);
    }

    /// <summary>第二步：按表单里的作者分配与附件开关跑导入，完了删暂存。</summary>
    /// <param name="form">表单。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>视图；令牌过期时 <c>Error</c> 有话。</returns>
    public async Task<(ImportRunView? View, string? Error)> RunAsync(IFormCollection form, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (importer is null)
        {
            return (null, NotInstalled);
        }

        var token = form[TokenField].ToString();
        if (token.Length != 32 || !token.All(char.IsAsciiHexDigitLower) || !File.Exists(PathFor(token)))
        {
            return (null, translator["Transfer.TheUploadedFileHasExpiredPleaseGoBackAndUpload"].Value);
        }

        var path = PathFor(token);
        var assignments = new Dictionary<string, WxrAuthorAssignment>(StringComparer.Ordinal);
        for (var i = 0; form.ContainsKey($"imported_authors[{i}]"); i++)
        {
            var login = form[$"imported_authors[{i}]"].ToString().Trim();
            if (login.Length == 0)
            {
                continue;
            }

            var create = form[$"user_new[{i}]"].ToString().Trim();
            var mapped = long.TryParse(form[$"user_map[{i}]"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : (long?)null;
            // WordPress 的优先序：选了已有用户就用它，否则填了新用户名就建，都没有按文件里的登录名
            assignments[login] = new WxrAuthorAssignment { ExistingUserId = mapped, CreateUserName = mapped is null && create.Length > 0 ? create : null };
        }

        var allowUnfiltered = await admin.HasAsync(Capabilities.HtmlUnfiltered, cancellationToken);
        var options = new WxrImportOptions
        {
            Authors = assignments,
            FallbackAuthorId = admin.UserId,
            AllowCustomCss = allowUnfiltered,
            AllowUnfilteredHtml = allowUnfiltered,
            FetchAttachments = form[FetchField].ToString() == "1",
        };

        WxrImportReport report;
        try
        {
            await using var stream = File.OpenRead(path);
            report = await importer.ImportAsync(stream, options, cancellationToken);
        }
        catch (WxrFormatException ex)
        {
            TryDelete(path);
            return (null, translator["Transfer.TheFileIsNotAValidWXRFile", ex.Message].Value);
        }

        TryDelete(path);
        await audit.WriteAsync(new AuditEntryDraft
        {
            Action = AuditActions.Import,
            ObjectType = AuditObjectTypes.Site,
            ObjectTitle = admin.Site.Name,
            Summary = $"导入 WXR：内容 {report.Contents}、媒体 {report.Media}、评论 {report.Comments}、术语 {report.Terms}、用户 {report.Users}，跳过 {report.Skipped}，问题 {report.Problems.Count} 条", // i18n: ignore（写进审计表的记录，按写入时的原文存）
        }, CancellationToken.None);
        return (new ImportRunView(report), null);
    }

    /// <summary>导出页的筛选项。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>视图。</returns>
    public async Task<ExportPageView> ExportViewAsync(CancellationToken cancellationToken = default)
    {
        var categories = new List<NpOption> { new("", translator["PatternsPanel.All"].Value) };
        if (await terms.QueryAsync(new TermQuery { Taxonomy = "category", PageSize = TermQuery.MaxPageSize, Order = TermOrder.Name }, cancellationToken) is { } page)
        {
            categories.AddRange(page.Items.Select(static t => new NpOption(t.Slug, t.Name)));
        }

        var authors = new List<NpOption> { new("", translator["PatternsPanel.All"].Value) };
        authors.AddRange((await users.QueryAsync(new UserQuery { PageSize = UserQuery.MaxPageSize, Order = UserOrder.DisplayName }, cancellationToken)).Items.Select(static u => new NpOption(u.Id.ToString(CultureInfo.InvariantCulture), u.DisplayName)));
        var custom = types.All.Where(static t => (t.IsPublic || t.ShowInAdmin) && t.Name is not ("post" or "page" or "media")).ToList();
        return new ExportPageView(categories, authors, custom, types.Find("post") is not null, types.Find("page") is not null, types.Find("media") is not null);
    }

    /// <summary>「将文章分配给已有用户」下拉：全部用户（最多 200 个）。</summary>
    private async Task<IReadOnlyList<NpOption>> UserOptionsAsync(CancellationToken cancellationToken)
    {
        var options = new List<NpOption> { new("0", translator["SiteOptions.Select"].Value) };
        options.AddRange((await users.QueryAsync(new UserQuery { PageSize = UserQuery.MaxPageSize, Order = UserOrder.DisplayName }, cancellationToken)).Items.Select(u => new NpOption(u.Id.ToString(CultureInfo.InvariantCulture), translator["Supports.Label", u.DisplayName, u.UserName].Value)));
        return options;
    }

    private static string PathFor(string token) => Path.Combine(Directory, token + ".xml");

    /// <summary>删掉过期的暂存。</summary>
    private void Cleanup()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return;
        }

        var cutoff = time.GetUtcNow().UtcDateTime - PendingFor;
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.xml"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
            catch (IOException ex)
            {
                AdminLog.ImportCleanupFailed(logger, ex, file);
            }
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            AdminLog.ImportCleanupFailed(logger, ex, path);
        }
    }
}
