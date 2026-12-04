using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Themes;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>编辑页表单里的值（字符串形态）：从内容生成用来回填，从表单解析用来保存；保存没通过时原样回到页面。</summary>
public sealed record ContentEditInput
{
    /// <summary>标题。</summary>
    public string Title { get; init; } = "";

    /// <summary>别名；空的由存储按标题生成。</summary>
    public string? Slug { get; init; }

    /// <summary>正文模式：<c>classic</c> 经典编辑器（缺省，照 WordPress）/ <c>blocks</c> 区块 / <c>text</c> 纯文本。</summary>
    public string Mode { get; init; } = ContentEditService.Modes.Classic;

    /// <summary>经典编辑器的 HTML（经典模式；表单字段 <c>content</c>，同 WordPress）。</summary>
    public string Content { get; init; } = "";

    /// <summary>作者在经典编辑表单中明确确认将结构化正文转换为 HTML。</summary>
    public bool ConvertBody { get; init; }

    /// <summary>表单打开时显示受保护的区块正文。</summary>
    public bool ProtectedBody { get; init; }

    /// <summary>区块树 JSON（区块模式）。</summary>
    public string BodyJson { get; init; } = "";

    /// <summary>纯文本正文（纯文本模式）。</summary>
    public string Text { get; init; } = "";

    /// <summary>摘要。</summary>
    public string? Excerpt { get; init; }

    /// <summary>经典编辑器显式选择的文章形式。</summary>
    public string? Format { get; init; }

    /// <summary>状态下拉的值。</summary>
    public string Status { get; init; } = ContentStatus.Draft;

    /// <summary>
    /// 可见性（表单字段 <c>visibility</c>，同 WordPress 的 <c>#visibility-radio-select</c>）：<c>public</c> / <c>password</c> / <c>private</c>；
    /// <see langword="null"/> 表示这张表单没有这组控件（自动保存、没有发布能力），保存时不动密码与置顶。
    /// </summary>
    public string? Visibility { get; init; }

    /// <summary>访问密码（<see langword="null"/> 不保护）；可见性不是密码保护时为 <see langword="null"/>。</summary>
    public string? Password { get; init; }

    /// <summary>置顶（只有声明了 <see cref="ContentFeature.Sticky"/> 的类型有）。</summary>
    public bool Sticky { get; init; }

    /// <summary>
    /// 允许评论（表单字段 <c>commentsOpen=open</c>，同 WordPress「讨论」框的 <c>comment_status</c>）；
    /// <see langword="null"/> 表示这张表单没有这个控件（<c>commentsPresent</c> 不在），保存时由内容存储应用新建默认值或保留原值。
    /// </summary>
    public bool? CommentsOpen { get; init; }

    /// <summary>发布时间：定时（<see langword="true"/>）还是立即。</summary>
    public bool Later { get; init; }

    /// <summary>
    /// 表单来自经典编辑器的「发布」框（带 <c>origDate</c>）：已发布 / 已计划 / 私密的内容点主按钮「更新」时按状态下拉保存，
    /// 下拉改成草稿或待审就退回去（同 WordPress，那时主按钮只是保存）。
    /// </summary>
    public bool PublishBox { get; init; }

    /// <summary>定时的发布时间（站点时区的 <c>yyyy-MM-ddTHH:mm</c>）。</summary>
    public string? PublishedAtLocal { get; init; }

    /// <summary>作者。</summary>
    public long? AuthorId { get; init; }

    /// <summary>父级。</summary>
    public long? ParentId { get; init; }

    /// <summary>排序值。</summary>
    public int SortOrder { get; init; }

    /// <summary>模板。</summary>
    public string? Template { get; init; }

    /// <summary>分层分类法：分类法 → 勾选的术语 ID。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<long>> TermIds { get; init; } = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);

    /// <summary>平铺分类法：分类法 → 逗号分隔的术语名。</summary>
    public IReadOnlyDictionary<string, string> TermNames { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>特色图媒体 ID。</summary>
    public long? FeaturedMediaId { get; init; }

    /// <summary>外部特色图地址（与 <see cref="FeaturedMediaId"/> 互斥）。</summary>
    public string? FeaturedImageUrl { get; init; }

    /// <summary>外部特色图替代文本。</summary>
    public string? FeaturedImageAlt { get; init; }

    /// <summary>字段值（存储形状）。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>打开时的版本号（并发检查）。</summary>
    public int Version { get; init; }

    /// <summary>冲突后选择「覆盖」：不检查版本。</summary>
    public bool Force { get; init; }

    /// <summary>不动正文、摘要与字段（列表页的快速编辑 / 批量编辑：表单里没有这些）。</summary>
    public bool KeepBody { get; init; }
}

/// <summary>侧栏里一个分类法面板的数据。</summary>
/// <param name="Taxonomy">分类法。</param>
/// <param name="CanAssign">能挂术语。</param>
/// <param name="CanManage">能新建术语。</param>
/// <param name="Tree">分层：全部术语按父子排好并带深度。</param>
/// <param name="Selected">分层：勾选的术语 ID。</param>
/// <param name="Names">平铺：逗号分隔的术语名。</param>
public sealed record ContentEditTaxonomy(TaxonomyDefinition Taxonomy, bool CanAssign, bool CanManage, IReadOnlyList<(Term Term, int Depth)> Tree, IReadOnlySet<long> Selected, string Names)
{
    /// <summary>分层：经典编辑页的勾选列表（照 WordPress wp_terms_checklist：勾选的排最上面，再是其余的；子术语嵌在父术语下面）。</summary>
    public IReadOnlyList<ContentEditTermNode> Checklist { get; init; } = [];

    /// <summary>分层：「最多使用」标签页（挂着内容最多的 10 个，没有内容的不列，同 WordPress wp_popular_terms_checklist）。</summary>
    public IReadOnlyList<Term> Popular { get; init; } = [];

    /// <summary>分层：快速添加的「— 父级分类 —」下拉（值、带缩进的文字、深度）。</summary>
    public IReadOnlyList<(string Value, string Label, int Depth)> ParentOptions { get; init; } = [];
}

/// <summary>勾选列表里的一项与它的子项。</summary>
/// <param name="Term">术语。</param>
/// <param name="Children">子项。</param>
public sealed record ContentEditTermNode(Term Term, IReadOnlyList<ContentEditTermNode> Children);

/// <summary>侧栏修订列表的一行。</summary>
/// <param name="Revision">修订。</param>
/// <param name="KindLabel">种类（修订 / 发布 / 自动保存）。</param>
/// <param name="AuthorName">作者名。</param>
public sealed record ContentEditRevision(Revision Revision, string KindLabel, string AuthorName);

/// <summary>保存时发现别人改过（P06b）。</summary>
/// <param name="Who">改的人。</param>
/// <param name="When">什么时候。</param>
/// <param name="Version">现在的版本号。</param>
public sealed record ContentEditConflict(string Who, DateTimeOffset When, int Version);

/// <summary>内容编辑页（35 P05）的数据。</summary>
public sealed record ContentEditModel
{
    /// <summary>内容类型。</summary>
    public required ContentTypeDefinition Type { get; init; }

    /// <summary>正在编辑的内容；新建为 <see langword="null"/>。</summary>
    public Content? Existing { get; init; }

    /// <summary>表单值。</summary>
    public required ContentEditInput Input { get; init; }

    /// <summary>新建。</summary>
    public bool IsNew => Existing is null;

    /// <summary>能发布（否则只能提交审核）。</summary>
    public bool CanPublish { get; init; }

    /// <summary>能移到回收站。</summary>
    public bool CanDelete { get; init; }

    /// <summary>能换作者（编辑别人的内容）。</summary>
    public bool CanChangeAuthor { get; init; }

    /// <summary>状态下拉的选项（按能力过滤）。</summary>
    public IReadOnlyList<NpOption> StatusOptions { get; init; } = [];

    /// <summary>作者下拉的候选。</summary>
    public IReadOnlyList<NpOption> Authors { get; init; } = [];

    /// <summary>父级下拉的候选。</summary>
    public IReadOnlyList<NpOption> Parents { get; init; } = [];

    /// <summary>
    /// 模板下拉的选项（<see cref="ContentEditService.DefaultTemplate"/>「默认模板」打头，再是主题声明的）；
    /// 空表示不出「模板」这一项（同 WordPress 的 <c>get_page_templates()</c> 为空）。
    /// </summary>
    public IReadOnlyList<NpOption> TemplateOptions { get; init; } = [];

    /// <summary>挂接的分类法。</summary>
    public IReadOnlyList<ContentEditTaxonomy> Taxonomies { get; init; } = [];

    /// <summary>特色图：地址与名字。</summary>
    public (string? Url, string Name)? Featured { get; init; }

    /// <summary>汇总错误。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>逐字段错误（字段名 → 一句话）。</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>最近的修订（新的在前）。</summary>
    public IReadOnlyList<ContentEditRevision> Revisions { get; init; } = [];

    /// <summary>修订总数。</summary>
    public int RevisionCount { get; init; }

    /// <summary>并发冲突。</summary>
    public ContentEditConflict? Conflict { get; init; }

    /// <summary>永久链接的前缀（slug 之前的部分）；类型不公开为 <see langword="null"/>。</summary>
    public string? PermalinkPrefix { get; init; }

    /// <summary>永久链接里 slug 之后的部分（比如 <c>.html</c>）；没有为空串。</summary>
    public string PermalinkSuffix { get; init; } = "";

    /// <summary>前台地址（已发布）。</summary>
    public string? ViewUrl { get; init; }

    /// <summary>草稿预览地址（已存在的内容）。</summary>
    public string? PreviewUrl { get; init; }

    /// <summary>当前作者名。</summary>
    public string? AuthorName { get; init; }

    /// <summary>语言。</summary>
    public string Locale { get; init; } = "";

    /// <summary>上次保存。</summary>
    public DateTimeOffset? SavedAt { get; init; }

    /// <summary>当前状态的标签与色调。</summary>
    public (string Label, NpTone Tone)? StatusBadge { get; init; }

    /// <summary>在回收站里（只读）。</summary>
    public bool InTrash { get; init; }

    /// <summary>没有权限时需要的能力；有权限为 <see langword="null"/>。</summary>
    public IReadOnlyList<string>? Denied { get; init; }
}

/// <summary>保存的结果。</summary>
public abstract record ContentEditOutcome
{
    /// <summary>保存成功。</summary>
    /// <param name="Content">保存后的内容。</param>
    /// <param name="Message">闪存文字。</param>
    public sealed record Saved(Content Content, string Message) : ContentEditOutcome;

    /// <summary>没通过：回到页面列出原因。</summary>
    /// <param name="Errors">汇总错误。</param>
    /// <param name="FieldErrors">逐字段错误。</param>
    public sealed record Invalid(IReadOnlyList<string> Errors, IReadOnlyDictionary<string, string> FieldErrors) : ContentEditOutcome;

    /// <summary>别人改过：回到页面弹冲突对话框。</summary>
    /// <param name="Conflict">冲突。</param>
    public sealed record Conflicted(ContentEditConflict Conflict) : ContentEditOutcome;

    /// <summary>没有权限。</summary>
    /// <param name="Required">需要的能力。</param>
    public sealed record Denied(IReadOnlyList<string> Required) : ContentEditOutcome;
}

/// <summary>
/// 组装内容编辑页（35 P05 / P06）：读内容或表单得到 <see cref="ContentEditInput"/>，补齐侧栏数据；保存时把表单变成 <see cref="ContentDraft"/>
/// （正文按模式解析、字段经编辑器注册表、平铺分类法的术语名解析或新建），逐项做对象级授权，冲突与否决都带着用户填的值回到页面。请求作用域。
/// </summary>
public sealed class ContentEditService(
    IContentStore contents,
    IContentAuthorizer authorizer,
    ICapabilityChecker capabilities,
    IContentStatusRegistry statuses,
    ITaxonomyRegistry taxonomies,
    ITermStore terms,
    IUserDirectory users,
    IMediaLibrary media,
    IPermalinkRouter permalinks,
    IAdminFieldEditorRegistry editors,
    ISlugGenerator slugs,
    ISiteInfo site,
    AdminClock clock,
    IServiceProvider services,
    IStringLocalizer translator, IStringLocalizerFactory localizers, WritingSettingsService? postFormats = null)
{
    /// <summary>正文的编辑方式（表单字段 <c>mode</c>，地址参数 <c>editor</c> 用 classic / block 切换）。</summary>
    public static class Modes
    {
        /// <summary>经典编辑器：整段 HTML，存成一个 <c>core/freeform</c> 区块。</summary>
        public const string Classic = "classic";

        /// <summary>区块编辑器。</summary>
        public const string Blocks = "blocks";

        /// <summary>纯文本（每行一段）。</summary>
        public const string Text = "text";
    }

    /// <summary>经典区块的类型名。</summary>
    public const string FreeformBlock = "core/freeform";

    /// <summary>模板下拉里「默认模板」那一项的值（同 WordPress 的 <c>&lt;option value="default"&gt;</c>）：存起来是空的。</summary>
    public const string DefaultTemplate = "default";

    /// <summary>表单里的动作。</summary>
    public static class Actions
    {
        /// <summary>按状态下拉保存。</summary>
        public const string Save = "save";

        /// <summary>发布（或定时）。</summary>
        public const string Publish = "publish";

        /// <summary>提交审核。</summary>
        public const string Submit = "submit";

        /// <summary>移到回收站。</summary>
        public const string Trash = "trash";

        /// <summary>自动保存（脚本用 fetch 提交）。</summary>
        public const string Autosave = "autosave";

        /// <summary>恢复到某个修订：<c>restore:{revisionId}</c>。</summary>
        public const string Restore = "restore";
    }

    private const int RecentRevisions = 5;

    /// <summary>打开编辑页：读内容（或准备新建），做授权，组装页面数据。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="id">内容 ID；新建为 <see langword="null"/>。</param>
    /// <param name="user">当前用户。</param>
    /// <param name="allRevisions">侧栏列出全部修订（否则最近 5 条）。</param>
    /// <param name="editor">经典编辑器插件允许切换时，由地址指定的编辑器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；内容不存在或类型不符为 <see langword="null"/>。</returns>
    public Task<ContentEditModel?> LoadAsync(ContentTypeDefinition type, long? id, ClaimsPrincipal user, bool allRevisions = false, string? editor = null, CancellationToken cancellationToken = default) =>
        LoadCoreAsync(type, id, user, allRevisions, editor, editorPage: false, cancellationToken);

    // 区块编辑页只显示当前用户的自动保存提示；经典编辑页仍显示全部修订。
    internal Task<ContentEditModel?> LoadEditorPageAsync(ContentTypeDefinition type, long? id, ClaimsPrincipal user, string? editor, CancellationToken cancellationToken) =>
        LoadCoreAsync(type, id, user, allRevisions: true, editor, editorPage: true, cancellationToken);

    private async Task<ContentEditModel?> LoadCoreAsync(ContentTypeDefinition type, long? id, ClaimsPrincipal user, bool allRevisions, string? editor, bool editorPage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(user);
        Content? existing = null;
        if (id is { } contentId)
        {
            existing = await contents.GetAsync(contentId, cancellationToken);
            if (existing is null || existing.Type != type.Name)
            {
                return null;
            }
        }

        var denied = await DeniedAsync(type, existing, ContentOperation.Edit, user, cancellationToken);
        var selected = await services.GetRequiredService<ClassicEditorSelection>().ResolveAsync(type, existing, user, editor, cancellationToken);
        var input = existing is null
            ? NewInput(user) with
            {
                CommentsOpen = type.Has(ContentFeature.Comments) ? await DefaultCommentsOpenAsync(type.Name, cancellationToken) : null,
                Format = postFormats?.Supported(type.Name).Count > 0 ? await postFormats.DefaultAsync(cancellationToken) : null,
            }
            : await FromContentAsync(existing, cancellationToken);
        input = await PopulateEditorBodyAsync(input, existing, selected, editorPage, cancellationToken);
        return await BuildAsync(type, existing, input, user, [], new Dictionary<string, string>(StringComparer.Ordinal), null, denied, cancellationToken, allRevisions, onlyAutosave: editorPage && input.Mode == Modes.Blocks);
    }

    /// <summary>保存失败后：用用户填的值重新组装页面。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="existing">正在编辑的内容。</param>
    /// <param name="input">表单值。</param>
    /// <param name="user">当前用户。</param>
    /// <param name="outcome">保存的结果。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public Task<ContentEditModel> RebuildAsync(ContentTypeDefinition type, Content? existing, ContentEditInput input, ClaimsPrincipal user, ContentEditOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var rebuilt = ForRebuild(input);
        return outcome switch
        {
            ContentEditOutcome.Invalid invalid => BuildAsync(type, existing, rebuilt, user, invalid.Errors, invalid.FieldErrors, null, null, cancellationToken),
            ContentEditOutcome.Conflicted conflicted => BuildAsync(type, existing, rebuilt, user, [], new Dictionary<string, string>(StringComparer.Ordinal), conflicted.Conflict, null, cancellationToken),
            ContentEditOutcome.Denied denied => BuildAsync(type, existing, rebuilt, user, [], new Dictionary<string, string>(StringComparer.Ordinal), null, denied.Required, cancellationToken),
            _ => BuildAsync(type, existing, rebuilt, user, [], new Dictionary<string, string>(StringComparer.Ordinal), null, null, cancellationToken),
        };
    }

    /// <summary>
    /// 保存没通过要重组页面时：纯文本模式（表单直接提交的 <c>mode=text</c>，区块编辑页改成前端应用后没有自己的表单了）
    /// 按「每行一段」转成 HTML 回到经典编辑器，用户填的字不丢；区块模式仍回区块编辑页（文章走 REST，表单只是兜底）。
    /// </summary>
    private static ContentEditInput ForRebuild(ContentEditInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Mode != Modes.Text)
        {
            return input;
        }

        var paragraphs = input.Text.Split('\n')
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 0)
            .Select(static line => "<p>" + System.Net.WebUtility.HtmlEncode(line) + "</p>");
        return input with { Mode = Modes.Classic, Content = string.Join("\n", paragraphs) };
    }

    /// <summary>解析表单。</summary>
    /// <param name="form">提交的表单。</param>
    /// <param name="type">内容类型。</param>
    /// <param name="existing">正在编辑的内容（字段没渲染时保留原值）。</param>
    /// <returns>表单值与逐字段错误。</returns>
    public (ContentEditInput Input, IReadOnlyDictionary<string, string> FieldErrors) Parse(IFormCollection form, ContentTypeDefinition type, Content? existing)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(type);
        var termIds = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        var termNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var taxonomy in TaxonomiesOf(type))
        {
            if (taxonomy.Hierarchical)
            {
                if (form.ContainsKey("terms." + taxonomy.Name + ".present"))
                {
                    termIds[taxonomy.Name] = [.. form["terms." + taxonomy.Name].Select(static v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(static id => id > 0)];
                }
            }
            else if (form.TryGetValue("terms." + taxonomy.Name + ".names", out var names))
            {
                termNames[taxonomy.Name] = names.ToString();
            }
        }

        var fields = AdminFieldForm.Read(type.Fields, form, services, editors, existing?.Fields, type.PluginId);

        // 可见性照 WordPress _wp_translate_postdata：公开 → 清掉密码；密码保护 → 去掉置顶；私密 → 状态私密、清掉密码、去掉置顶
        var visibility = Text(form, "visibility") switch { "private" => "private", "password" => "password", "public" => "public", _ => null };
        var input = new ContentEditInput
        {
            Title = Text(form, "title") ?? "",
            Slug = Text(form, "slug"),
            Mode = type.BlockEditorOnly ? Modes.Blocks : Text(form, "mode") switch { Modes.Text => Modes.Text, Modes.Blocks => Modes.Blocks, _ => Modes.Classic },
            Content = form["content"].ToString(),
            ProtectedBody = Text(form, "protectedBody") == "1",
            ConvertBody = type.Has(ContentFeature.Revisions) && Text(form, "convertBody") == "1",
            BodyJson = form["body"].ToString(),
            Text = form["text"].ToString(),
            Excerpt = Text(form, "excerpt"),
            Format = Text(form, "post_format") is { } format ? format == "0" ? PostFormats.Standard : format : null,
            Status = visibility switch
            {
                "private" => ContentStatus.Private,
                "public" or "password" when Text(form, "status") == ContentStatus.Private => ContentStatus.Published,
                _ => Text(form, "status") ?? ContentStatus.Draft,
            },
            Visibility = visibility,
            Password = visibility == "password" ? Text(form, "password") : null,
            Sticky = visibility == "public" && Text(form, "sticky") is not null,
            CommentsOpen = form.ContainsKey("commentsPresent") ? Text(form, "commentsOpen") is not null : null,
            Later = Text(form, "when") == "later" || DateEdited(form),
            PublishBox = Text(form, "origDate") is not null,
            PublishedAtLocal = DateParts(form) ?? Text(form, "publishedAt"),
            AuthorId = Long(form, "authorId"),
            ParentId = Long(form, "parentId"),
            SortOrder = int.TryParse(Text(form, "sortOrder"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sort) ? sort : 0,
            Template = Text(form, "template"),
            TermIds = termIds,
            TermNames = termNames,
            FeaturedMediaId = Long(form, "featuredMediaId"),
            FeaturedImageUrl = Text(form, "featuredImageUrl"),
            FeaturedImageAlt = Text(form, "featuredImageAlt"),
            Fields = fields.Values,
            Version = int.TryParse(Text(form, "version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 0,
            Force = Text(form, "force") == "1",
        };
        return (input, fields.Errors);
    }

    /// <summary>保存：按动作定状态，做对象级授权，表单变草稿，交给存储。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="existing">正在编辑的内容；新建为 <see langword="null"/>。</param>
    /// <param name="input">表单值。</param>
    /// <param name="fieldErrors">解析表单时的逐字段错误。</param>
    /// <param name="action">动作（<see cref="Actions"/>）。</param>
    /// <param name="user">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ContentEditOutcome> SaveAsync(ContentTypeDefinition type, Content? existing, ContentEditInput input, IReadOnlyDictionary<string, string> fieldErrors, string action, ClaimsPrincipal user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(fieldErrors);
        ArgumentNullException.ThrowIfNull(user);
        var canPublish = await capabilities.HasAsync(user, Capabilities.Content(type.CapabilityType ?? type.Name, Capabilities.Publish), cancellationToken);
        var errors = new List<string>();

        // 1. 动作 → 状态
        var status = action switch
        {
            Actions.Publish when canPublish && input.Status == ContentStatus.Private => ContentStatus.Private,
            Actions.Publish when canPublish && input.PublishBox && existing?.Status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private && input.Status is ContentStatus.Draft or ContentStatus.Pending => input.Status,
            Actions.Publish when canPublish => ContentStatus.Published,
            Actions.Publish or Actions.Submit => ContentStatus.Pending,
            Actions.Trash => ContentStatus.Trashed,
            _ => input.Status,
        };
        if (action == Actions.Trash && existing is null)
        {
            errors.Add(translator["ContentEdit.NothingHasBeenSavedYetSoThereIsNothingTo"].Value);
        }

        if (!statuses.All.Any(s => s.Name == status))
        {
            errors.Add(translator["ContentEdit.InvalidStatus"].Value);
            status = ContentStatus.Draft;
        }

        if (NeedsPublish(status) && !canPublish)
        {
            errors.Add(translator["ContentEdit.YouDoNotHavePermissionToPublishSoYouCan"].Value);
        }

        if (input.Password is { } typed && typed.Trim().Length > ContentPassword.MaxLength)
        {
            errors.Add(translator["ContentEdit.PasswordsMayBeAtMostCharacters", ContentPassword.MaxLength].Value);
        }

        // 2. 发布时间：定时 = 将来的时间，状态变成 scheduled
        DateTimeOffset? publishedAt = null;
        if (input.Later)
        {
            if (input.PublishedAtLocal is { Length: > 0 } local && DateTime.TryParseExact(local, AdminClock.LocalFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                publishedAt = new DateTimeOffset(parsed, clock.Zone.GetUtcOffset(parsed));
                if (status == ContentStatus.Published && publishedAt > clock.Now)
                {
                    status = ContentStatus.Scheduled;
                }
            }
            else
            {
                errors.Add(translator["ContentEdit.APublishTimeIsRequiredInOrderToScheduleIt"].Value);
            }
        }

        // 3. 对象级授权
        var operation = status == ContentStatus.Trashed ? ContentOperation.Delete : NeedsPublish(status) && existing?.Status != status ? ContentOperation.Publish : ContentOperation.Edit;
        if (await DeniedAsync(type, existing, operation, user, cancellationToken) is { } denied)
        {
            return new ContentEditOutcome.Denied(denied);
        }

        // 4. 正文、术语、字段（快速编辑 / 批量编辑不带正文：原样保留）
        var bodyUpdate = BodyUpdate(input, existing);
        var body = bodyUpdate == ContentBodyUpdate.KeepExisting && existing is not null ? existing.Body : ParseBody(input, existing, errors, translator);
        var termsResult = await ResolveTermsAsync(type, existing, input, user, errors, cancellationToken);
        var template = await ResolveTemplateAsync(type, existing, input, errors, cancellationToken);
        var allFieldErrors = new Dictionary<string, string>(fieldErrors, StringComparer.Ordinal);
        if (errors.Count > 0 || allFieldErrors.Count > 0)
        {
            return new ContentEditOutcome.Invalid(errors, allFieldErrors);
        }

        var canChangeAuthor = await capabilities.HasAsync(user, Capabilities.Content(type.CapabilityType ?? type.Name, Capabilities.EditOthers), cancellationToken);
        var draft = (existing?.ToDraft() ?? new ContentDraft(type.Name) { AuthorId = user.GetUserId(), Locale = site.Current.Locale }) with
        {
            Title = input.Title,
            Slug = string.IsNullOrWhiteSpace(input.Slug) ? (existing?.Slug is { Length: > 0 } ? existing.Slug : null) : CleanSlug(input.Slug),
            Status = status,
            // 可见性：表单没有这组控件（自动保存、没有发布能力）就保留现在的密码与置顶
            Password = input.Visibility is not null && type.IsPublic ? input.Password : existing?.Password,
            Sticky = input.Visibility is not null && type.Has(ContentFeature.Sticky) ? input.Sticky : existing?.Sticky ?? false,
            // 允许评论：类型支持且表单里有这个控件才写，否则交给内容库决定新内容的默认值或保留已有值。
            CommentsOpen = type.Has(ContentFeature.Comments) ? input.CommentsOpen : null,
            Excerpt = input.Excerpt,
            Body = body,
            BodyUpdate = bodyUpdate,
            Fields = input.Fields,
            Terms = termsResult,
            Format = input.Format,
            FeaturedMediaId = type.Supports.HasFlag(ContentFeature.FeaturedImage) ? input.FeaturedMediaId : existing?.FeaturedMediaId,
            FeaturedImageUrl = type.Supports.HasFlag(ContentFeature.FeaturedImage) ? input.FeaturedImageUrl : existing?.FeaturedImageUrl,
            FeaturedImageAlt = type.Supports.HasFlag(ContentFeature.FeaturedImage) ? input.FeaturedImageAlt : existing?.FeaturedImageAlt,
            AuthorId = canChangeAuthor && input.AuthorId is { } author ? author : existing?.AuthorId ?? user.GetUserId(),
            ParentId = type.Supports.HasFlag(ContentFeature.Hierarchy) ? input.ParentId : existing?.ParentId,
            SortOrder = type.Supports.HasFlag(ContentFeature.Ordering) ? input.SortOrder : existing?.SortOrder ?? 0,
            Template = template,
            // 私密也记发布时间（同 WordPress 的 post_date；内容库只给 published 补现在）
            PublishedAt = publishedAt ?? (input.Later ? existing?.PublishedAt : status == ContentStatus.Private ? existing?.PublishedAt ?? clock.Now : null),
            Version = existing is null ? 0 : input.Force ? existing.Version : input.Version,
            AllowUnfilteredHtml = await capabilities.HasAsync(user, Capabilities.HtmlUnfiltered, cancellationToken),
        };

        try
        {
            var result = await contents.SaveAsync(draft, cancellationToken);
            if (result.Vetoed || result.Content is null)
            {
                return new ContentEditOutcome.Invalid(result.Messages.Count > 0 ? result.Messages : [translator["Comments.NothingWasSaved"].Value], allFieldErrors);
            }

            return new ContentEditOutcome.Saved(result.Content, Message(action, result.Content, existing, translator));
        }
        catch (ContentConflictException)
        {
            var current = existing is null ? null : await contents.GetAsync(existing.Id, cancellationToken);
            var who = current?.AuthorId is { } authorId ? (await users.GetAsync(authorId, cancellationToken))?.DisplayName : null;
            return new ContentEditOutcome.Conflicted(new ContentEditConflict(who ?? translator["ContentEdit.SomeoneElse"].Value, current?.UpdatedAt ?? clock.Now, current?.Version ?? input.Version));
        }
        catch (ContentException exception)
        {
            return new ContentEditOutcome.Invalid([exception.Message], allFieldErrors);
        }
    }

    /// <summary>自动保存：表单变草稿（状态等沿用当前内容），存成当前用户的自动保存修订。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="existing">正在编辑的内容。</param>
    /// <param name="input">表单值。</param>
    /// <param name="user">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>修订；没有权限为 <see langword="null"/>。</returns>
    public async Task<Revision?> AutosaveAsync(ContentTypeDefinition type, Content existing, ContentEditInput input, ClaimsPrincipal user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(input);
        if (await DeniedAsync(type, existing, ContentOperation.Edit, user, cancellationToken) is not null)
        {
            return null;
        }

        var errors = new List<string>();
        var bodyUpdate = BodyUpdate(input, existing);
        var body = bodyUpdate == ContentBodyUpdate.KeepExisting ? existing.Body : ParseBody(input, existing, errors, translator);
        var draft = existing.ToDraft() with
        {
            Title = input.Title,
            Excerpt = input.Excerpt,
            Body = body,
            BodyUpdate = bodyUpdate,
            AllowUnfilteredHtml = await capabilities.HasAsync(user, Capabilities.HtmlUnfiltered, cancellationToken),
            Version = input.Version,
            Fields = input.Fields,
        };
        return await contents.AutosaveAsync(draft, cancellationToken);
    }

    /// <summary>恢复到某个修订。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="existing">正在编辑的内容。</param>
    /// <param name="revisionId">修订 ID。</param>
    /// <param name="version">打开时的版本号。</param>
    /// <param name="user">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ContentEditOutcome> RestoreAsync(ContentTypeDefinition type, Content existing, long revisionId, int version, ClaimsPrincipal user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(existing);
        if (await DeniedAsync(type, existing, ContentOperation.Edit, user, cancellationToken) is { } denied)
        {
            return new ContentEditOutcome.Denied(denied);
        }

        try
        {
            var result = await contents.RestoreAsync(existing.Id, revisionId, version, cancellationToken);
            return result.Vetoed || result.Content is null
                ? new ContentEditOutcome.Invalid(result.Messages.Count > 0 ? result.Messages : [translator["ContentEdit.ItWasNotRestored"].Value], new Dictionary<string, string>(StringComparer.Ordinal))
                : new ContentEditOutcome.Saved(result.Content, translator["RevisionsApp.RestoredToThatVersion"].Value);
        }
        catch (ContentConflictException)
        {
            var who = existing.AuthorId is { } authorId ? (await users.GetAsync(authorId, cancellationToken))?.DisplayName : null;
            return new ContentEditOutcome.Conflicted(new ContentEditConflict(who ?? translator["ContentEdit.SomeoneElse"].Value, existing.UpdatedAt, existing.Version));
        }
        catch (ContentException exception)
        {
            return new ContentEditOutcome.Invalid([exception.Message], new Dictionary<string, string>(StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// 列表页的快速编辑（WordPress inline-save）：以这条内容现在的值为底，换上表单里的标题、别名、日期（年月日时分与打开时不同才算改了）、
    /// 作者、密码 / 私密 / 置顶 / 允许评论 / 状态（publish / future / pending / draft）、父级、排序、模板与术语；正文不动。
    /// 版本号用打开列表时那一行的，被别人改过就是冲突。
    /// </summary>
    /// <param name="type">内容类型。</param>
    /// <param name="existing">内容。</param>
    /// <param name="form">快速编辑的表单。</param>
    /// <param name="user">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ContentEditOutcome> InlineSaveAsync(ContentTypeDefinition type, Content existing, IFormCollection form, ClaimsPrincipal user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(form);
        var input = await FromContentAsync(existing, cancellationToken) with { KeepBody = true, PublishBox = true };
        if (type.Supports.HasFlag(ContentFeature.Title) && form.ContainsKey("title"))
        {
            input = input with { Title = form["title"].ToString().Trim() };
        }

        if (form.ContainsKey("slug"))
        {
            input = input with { Slug = Text(form, "slug") };
        }

        if (DateEdited(form) && DateParts(form) is { } parts)
        {
            input = input with { Later = true, PublishedAtLocal = parts };
        }

        var keepPrivate = Text(form, "keepPrivate") == "private";
        var status = keepPrivate ? ContentStatus.Private : Text(form, "status") switch
        {
            "publish" or "future" => ContentStatus.Published,
            "pending" => ContentStatus.Pending,
            "draft" => ContentStatus.Draft,
            _ => input.Status == ContentStatus.Private ? ContentStatus.Published : input.Status,
        };
        input = input with { Status = status };

        // 密码与私密（同 WordPress wp_ajax_inline_save：勾了私密就等于可见性「私密」——状态私密、清掉密码、去掉置顶）；
        // 密码框是空的就等于不保护。置顶的复选框没勾时浏览器不提交，所以表单里另带一个 stickyPresent 说明这一组控件在
        if (keepPrivate)
        {
            input = input with { Visibility = "private", Password = null, Sticky = false };
        }
        else
        {
            if (form.ContainsKey("password"))
            {
                input = input with { Password = Text(form, "password") };
            }

            if (form.ContainsKey("stickyPresent"))
            {
                input = input with { Sticky = Text(form, "sticky") is not null };
            }

            input = input with { Visibility = input.Password is not null ? "password" : "public" };
        }

        // 允许评论：和置顶一样，复选框没勾时不提交，表单里另带 commentsPresent
        if (form.ContainsKey("commentsPresent"))
        {
            input = input with { CommentsOpen = Text(form, "commentsOpen") is not null };
        }

        if (form.ContainsKey("authorId"))
        {
            input = input with { AuthorId = Long(form, "authorId") ?? input.AuthorId };
        }

        if (form.ContainsKey("parentId"))
        {
            input = input with { ParentId = Long(form, "parentId") is { } parent && parent != existing.Id ? parent : null };
        }

        if (form.ContainsKey("sortOrder"))
        {
            input = input with { SortOrder = int.TryParse(Text(form, "sortOrder"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : 0 };
        }

        if (form.ContainsKey("template"))
        {
            input = input with { Template = Text(form, "template") };
        }

        var termIds = new Dictionary<string, IReadOnlyList<long>>(input.TermIds, StringComparer.Ordinal);
        var termNames = new Dictionary<string, string>(input.TermNames, StringComparer.Ordinal);
        foreach (var taxonomy in TaxonomiesOf(type))
        {
            if (taxonomy.Hierarchical && form.ContainsKey("terms." + taxonomy.Name + ".present"))
            {
                termIds[taxonomy.Name] = Ids(form["terms." + taxonomy.Name]);
            }
            else if (!taxonomy.Hierarchical && form.TryGetValue("terms." + taxonomy.Name + ".names", out var names))
            {
                termNames[taxonomy.Name] = names.ToString();
            }
        }

        input = input with
        {
            TermIds = termIds,
            TermNames = termNames,
            Version = int.TryParse(Text(form, "version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : existing.Version,
        };
        return await SaveAsync(type, existing, input, new Dictionary<string, string>(StringComparer.Ordinal), Actions.Save, user, cancellationToken);
    }

    /// <summary>
    /// 列表页的批量编辑（WordPress bulk_edit_posts）：每条以自己现在的值为底，只改表单里选了的——作者、父级（<c>-1</c> 无更改、<c>0</c> 无父级）、
    /// 模板（留空无更改、<c>default</c> 清空、其余要是主题声明过的）、状态（留空无更改）、置顶（<c>sticky</c> / <c>unsticky</c>，留空无更改）、
    /// 允许评论（<c>open</c> / <c>closed</c>，留空无更改）；
    /// 分层分类法：勾上的都挂上、仍是半选的（<c>terms.{分类法}.indeterminate</c>）各自保留、其余去掉；
    /// 不分层的把填的名字追加上去。逐条做对象级授权，没权限或失败的算失败、不中断。
    /// </summary>
    /// <param name="type">内容类型。</param>
    /// <param name="ids">选中的内容。</param>
    /// <param name="form">批量编辑的表单。</param>
    /// <param name="user">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功与失败的条数。</returns>
    public async Task<(int Succeeded, int Failed)> BulkEditAsync(ContentTypeDefinition type, IReadOnlyList<long> ids, IFormCollection form, ClaimsPrincipal user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(form);
        var succeeded = 0;
        var failed = 0;
        var author = Long(form, "authorId");
        var parentRaw = Text(form, "parentId");
        var template = Text(form, "template");
        var status = Text(form, "status") switch
        {
            "publish" => ContentStatus.Published,
            "private" => ContentStatus.Private,
            "pending" => ContentStatus.Pending,
            "draft" => ContentStatus.Draft,
            _ => null,
        };
        // 置顶（同 WordPress bulk_edit_posts 的 sticky / unsticky，「— 无更改 —」是空值）
        var sticky = Text(form, "sticky") switch
        {
            "sticky" => true,
            "unsticky" => false,
            _ => (bool?)null,
        };
        // 允许评论（同 WordPress 批量编辑的 comment_status：open / closed，「— 无更改 —」是空值）
        var commentsOpen = Text(form, "commentsOpen") switch
        {
            "open" => true,
            "closed" => false,
            _ => (bool?)null,
        };
        foreach (var id in ids.Distinct())
        {
            var existing = await contents.GetAsync(id, cancellationToken);
            if (existing is null || existing.Type != type.Name || existing.Status == ContentStatus.Trashed)
            {
                failed++;
                continue;
            }

            var input = await FromContentAsync(existing, cancellationToken) with { KeepBody = true, PublishBox = true };
            if (author is { } authorId)
            {
                input = input with { AuthorId = authorId };
            }

            if (parentRaw is not null and not "-1")
            {
                input = input with { ParentId = long.TryParse(parentRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent) && parent > 0 && parent != existing.Id ? parent : null };
            }

            if (template is not null)
            {
                input = input with { Template = template };
            }

            if (status is not null)
            {
                input = input with { Status = status };
            }

            if (sticky is { } stick)
            {
                input = input with { Sticky = stick };
            }

            if (commentsOpen is { } comments)
            {
                input = input with { CommentsOpen = comments };
            }

            var termIds = new Dictionary<string, IReadOnlyList<long>>(input.TermIds, StringComparer.Ordinal);
            var termNames = new Dictionary<string, string>(input.TermNames, StringComparer.Ordinal);
            foreach (var taxonomy in TaxonomiesOf(type))
            {
                if (taxonomy.Hierarchical && form.ContainsKey("terms." + taxonomy.Name + ".present"))
                {
                    var checkedIds = Ids(form["terms." + taxonomy.Name]);
                    var partial = Ids(form["terms." + taxonomy.Name + ".indeterminate"]).ToHashSet();
                    var current = termIds.TryGetValue(taxonomy.Name, out var list) ? list : [];
                    termIds[taxonomy.Name] = [.. current.Where(partial.Contains).Concat(checkedIds.Where(t => !partial.Contains(t))).Distinct()];
                }
                else if (!taxonomy.Hierarchical && Text(form, "terms." + taxonomy.Name + ".names") is { } added)
                {
                    var before = termNames.TryGetValue(taxonomy.Name, out var names) ? names : "";
                    termNames[taxonomy.Name] = string.Join(translator.TranslateContext("标签分隔符", "ContentEdit.Label"), SplitNames(before).Concat(SplitNames(added)).Distinct(StringComparer.Ordinal));
                }
            }

            input = input with { TermIds = termIds, TermNames = termNames, Version = existing.Version };
            var outcome = await SaveAsync(type, existing, input, new Dictionary<string, string>(StringComparer.Ordinal), Actions.Save, user, cancellationToken);
            if (outcome is ContentEditOutcome.Saved)
            {
                succeeded++;
            }
            else
            {
                failed++;
            }
        }

        return (succeeded, failed);
    }

    /// <summary>
    /// 固定链接的样子（WordPress 的 sample-permalink）：把用户填的别名（没填就用标题）照保存时的规则变干净，同类型里被占用就加 -2、-3……
    /// 不保存任何东西。
    /// </summary>
    /// <param name="type">内容类型。</param>
    /// <param name="id">正在编辑的内容；新建为 <see langword="null"/>。</param>
    /// <param name="slug">用户填的别名。</param>
    /// <param name="title">标题。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>干净且不重复的别名；标题和别名都生不出来时为空。</returns>
    public async Task<string> SampleSlugAsync(ContentTypeDefinition type, long? id, string? slug, string? title, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        var wanted = string.IsNullOrWhiteSpace(slug) ? slugs.Generate(title ?? "") : CleanSlug(slug);
        if (wanted.Length == 0)
        {
            return "";
        }

        var candidate = wanted;
        for (var i = 2; i < 1000; i++)
        {
            var taken = await contents.FindAsync(type.Name, candidate, cancellationToken);
            if (taken is null || taken.Id == id)
            {
                return candidate;
            }

            candidate = wanted + "-" + i.ToString(CultureInfo.InvariantCulture);
        }

        return candidate;
    }

    /// <summary>用户填的别名：合法就原样（去掉首尾空白），不合法（有空格、斜杠、?、#、%）照标题生成的规则变干净（同 WordPress sanitize_title）。</summary>
    private string CleanSlug(string slug)
    {
        var trimmed = slug.Trim();
        return Slugs.IsValid(trimmed) ? trimmed : slugs.Generate(trimmed);
    }

    /// <summary>术语名列表：英文逗号、中文逗号、顿号（WordPress 中文的标签分隔符）、换行都算分隔。</summary>
    private static IEnumerable<string> SplitNames(string names) =>
        names.Split([',', '，', '、', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal); // i18n: ignore（读表单时认的分隔符，不是界面文案）

    private static List<long> Ids(Microsoft.Extensions.Primitives.StringValues values) =>
        [.. values.Select(static v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(static id => id > 0).Distinct()];

    /// <summary>
    /// 这个类型可选的自定义模板（同 WordPress 的 <c>get_page_templates()</c>）：类型不公开、Shell 没注入
    /// <see cref="IContentTemplates"/>（没装主题子系统）或主题没给它声明都是空的。
    /// </summary>
    private async Task<IReadOnlyList<ContentTemplate>> TemplatesAsync(ContentTypeDefinition type, CancellationToken cancellationToken) =>
        type.IsPublic && services.GetService<IContentTemplates>() is { } catalog
            ? await catalog.ForTypeAsync(type.Name, cancellationToken)
            : [];

    /// <summary>
    /// 要存的模板：空或「默认模板」就是不用模板（存 <see langword="null"/>），其余必须是主题声明过的，不是就报「无效的页面模板。」
    /// （同 WordPress 的 <c>wp_insert_post</c>）；和内容原来的值一样时放过——换了主题不该让旧内容存不了。
    /// 类型不公开就一直保留原值（页面上没有这一项）。
    /// </summary>
    private async Task<string?> ResolveTemplateAsync(ContentTypeDefinition type, Content? existing, ContentEditInput input, List<string> errors, CancellationToken cancellationToken)
    {
        if (!type.IsPublic)
        {
            return existing?.Template;
        }

        var wanted = input.Template?.Trim() is { Length: > 0 } typed && typed != DefaultTemplate ? typed : null;
        if (wanted is null || wanted == existing?.Template)
        {
            return wanted;
        }

        if (!(await TemplatesAsync(type, cancellationToken)).Any(t => string.Equals(t.Name, wanted, StringComparison.Ordinal)))
        {
            errors.Add(translator["ContentEdit.InvalidPageTemplate"].Value);
        }

        return wanted;
    }

    /// <summary>这个类型挂接的分类法。</summary>
    /// <param name="type">内容类型。</param>
    /// <returns>分类法。</returns>
    public IReadOnlyList<TaxonomyDefinition> TaxonomiesOf(ContentTypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return [.. taxonomies.All.Where(t => t.ShowInAdmin && t.AppliesTo(type))];
    }

    private static bool NeedsPublish(string status) => status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private;

    /// <summary>经典编辑器「发布」框分开的年 / 月 / 日 / 时 / 分（同 WordPress 的 aa / mm / jj / hh / mn）拼成本地时间；没给或不合法为 <see langword="null"/>。</summary>
    private static string? DateParts(IFormCollection form)
    {
        int Part(string key) => int.TryParse(Text(form, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : -1;
        var (year, month, day, hour, minute) = (Part("aa"), Part("mm"), Part("jj"), Part("hh"), Part("mn"));
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Max(year, 1), Math.Clamp(month, 1, 12)) || hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return null;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{year:0000}-{month:00}-{day:00}T{hour:00}:{minute:00}");
    }

    /// <summary>年月日时分和打开页面时（<c>origDate</c>）不一样：用户改了发布时间，按定时 / 补填时间处理（同 WordPress 比较 hidden_aa 等）。</summary>
    private static bool DateEdited(IFormCollection form) => DateParts(form) is { } parts && Text(form, "origDate") is { } original && !string.Equals(parts, original, StringComparison.Ordinal);

    private static string? Text(IFormCollection form, string key) => form.TryGetValue(key, out var values) && values.Count > 0 && values[^1] is { } last && last.Trim() is { Length: > 0 } text ? text : null;

    private static long? Long(IFormCollection form, string key) => long.TryParse(Text(form, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static string Message(string action, Content saved, Content? before, IStringLocalizer translator) => action switch
    {
        Actions.Trash => translator["ContentEdit.MovedToTheTrash"].Value,
        Actions.Publish when saved.Status == ContentStatus.Scheduled => translator["ContentEdit.Scheduled"].Value,
        Actions.Publish when saved.Status == ContentStatus.Published => before?.Status == ContentStatus.Published ? translator["ContentEdit.Updated"].Value : translator["ContentEdit.Published"].Value,
        Actions.Publish when saved.Status == ContentStatus.Private => before?.Status == ContentStatus.Private ? translator["ContentEdit.Updated"].Value : translator["ContentEdit.PrivatelyPublished"].Value,
        Actions.Publish when saved.Status is ContentStatus.Draft or ContentStatus.Pending && before?.Status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private => translator["ContentEdit.Updated"].Value,
        Actions.Publish or Actions.Submit => translator["ContentEdit.SubmittedForReview"].Value,
        _ => translator["Mediapicker.Saved"].Value,
    };

    internal static bool HasStructuredBody(Content? content) => content is { Body.IsEmpty: false } && ClassicHtmlProperty(content.Body).ValueKind != JsonValueKind.String;

    private static ContentBodyUpdate BodyUpdate(ContentEditInput input, Content? existing)
    {
        if (input.KeepBody)
        {
            return ContentBodyUpdate.KeepExisting;
        }
        if (existing is null || input.Mode == Modes.Blocks || !(input.ProtectedBody || HasStructuredBody(existing)))
        {
            return ContentBodyUpdate.Replace;
        }
        return input.ConvertBody ? ContentBodyUpdate.ReplaceWithRevision : ContentBodyUpdate.KeepExisting;
    }

    private static BlockTree ParseBody(ContentEditInput input, Content? existing, List<string> errors, IStringLocalizer translator)
    {
        if (input.Mode == Modes.Classic)
        {
            // 区块编辑器也能只存一个经典区块。修改 HTML 时保留它的稳定 ID、绑定和其他区块属性。
            if (existing is not null && ClassicHtml(existing.Body) is { } previous)
            {
                var html = input.Content.Replace("\r\n", "\n", StringComparison.Ordinal);
                if (html == previous)
                {
                    return existing.Body;
                }
                if (!existing.Body.Equals(Classic(previous)))
                {
                    var tree = BlockTree.Parse(existing.Body.ToJson());
                    var block = tree.Blocks[0];
                    var attrs = System.Text.Json.Nodes.JsonObject.Create(block.Attrs!.Value)!;
                    attrs["html"] = html;
                    using var attributes = JsonDocument.Parse(attrs.ToJsonString());
                    block.Attrs = attributes.RootElement.Clone();
                    return tree;
                }
            }
            return Classic(input.Content);
        }

        if (input.Mode == Modes.Text)
        {
            return BlockTree.FromText(input.Text);
        }

        if (string.IsNullOrWhiteSpace(input.BodyJson))
        {
            return BlockTree.Empty;
        }

        try
        {
            return BlockTree.Parse(input.BodyJson);
        }
        catch (JsonException)
        {
            errors.Add(translator["ContentEdit.TheBlockDataForTheContentIsInvalidNothingWas"].Value);
            return existing?.Body ?? BlockTree.Empty;
        }
    }

    /// <summary>经典 HTML 存成一个经典区块；空白就是空正文。</summary>
    /// <param name="html">经典编辑器的 HTML。</param>
    /// <returns>区块树。</returns>
    public static BlockTree Classic(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return BlockTree.Empty;
        }

        var attrs = new System.Text.Json.Nodes.JsonObject { ["html"] = html.Replace("\r\n", "\n", StringComparison.Ordinal) };
        using var document = JsonDocument.Parse(attrs.ToJsonString());
        return new BlockTree { Blocks = [new Block { Type = FreeformBlock, Attrs = document.RootElement.Clone() }] };
    }

    /// <summary>正文是不是一个经典区块：是就给出它的 HTML，否则 <see langword="null"/>。</summary>
    /// <param name="body">正文。</param>
    /// <returns>经典 HTML。</returns>
    public static string? ClassicHtml(BlockTree body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var html = ClassicHtmlProperty(body);
        return html.ValueKind == JsonValueKind.String ? html.GetString() : null;
    }

    // 旧稿首次选择编辑器时只读区块类型和属性类型，避免复制整个 HTML 字符串。
    private static JsonElement ClassicHtmlProperty(BlockTree body) =>
        body.Blocks is [{ Type: FreeformBlock, Attrs: { ValueKind: JsonValueKind.Object } attrs }] && attrs.TryGetProperty("html", out var html) ? html : default;

    private async Task<ContentEditInput> PopulateEditorBodyAsync(ContentEditInput input, Content? existing, string editor, bool editorPage, CancellationToken cancellationToken)
    {
        // 编辑页的区块应用从 REST 加载正文。通用 LoadAsync 仍返回完整的可回填表单值。
        if (!editorPage && existing is { Body.IsEmpty: false })
        {
            input = input with { BodyJson = existing.Body.ToJson() };
        }
        if (editor == ClassicEditorSelection.Block)
        {
            return input with { Mode = Modes.Blocks, Content = editorPage || existing is null ? "" : ClassicHtml(existing.Body) ?? "" };
        }
        if (existing is not { Body.IsEmpty: false })
        {
            return input;
        }
        if (ClassicHtml(existing.Body) is { } classicHtml)
        {
            return input with { Content = classicHtml };
        }
        var renderer = services.GetService<IBlockRenderer>();
        var preview = renderer is null ? null : (await renderer.RenderAsync(existing.Body, null, cancellationToken)).Value;
        return input with { Content = preview?.Trim() ?? "" };
    }

    private async Task<IReadOnlyList<string>?> DeniedAsync(ContentTypeDefinition type, Content? existing, ContentOperation operation, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (existing is null)
        {
            return await authorizer.CanCreateAsync(user, type.Name, cancellationToken) ? null : authorizer.RequiredCapabilities(user, ContentOperation.Create, type.Name, null);
        }

        return await authorizer.CanAsync(user, operation, existing, cancellationToken) ? null : authorizer.RequiredCapabilities(user, operation, type.Name, existing);
    }

    private static ContentEditInput NewInput(ClaimsPrincipal user) => new() { AuthorId = user.GetUserId(), Status = ContentStatus.Draft };

    /// <summary>同 WordPress，新页面默认关闭评论，其他支持评论的新内容沿用「讨论」设置中的 <c>default_comment_status</c>。</summary>
    private async Task<bool> DefaultCommentsOpenAsync(string contentType, CancellationToken cancellationToken) =>
        contentType != "page" && (services.GetService<ISiteOptions>() is not { } options || (await options.DiscussionAsync(cancellationToken)).AllowComments);

    private async Task<ContentEditInput> FromContentAsync(Content content, CancellationToken cancellationToken)
    {
        var current = await terms.ForContentAsync(content.Id, cancellationToken);
        var termIds = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        var termNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (taxonomyName, list) in current)
        {
            if (taxonomies.Find(taxonomyName) is { Hierarchical: true })
            {
                termIds[taxonomyName] = [.. list.Select(static t => t.Id)];
            }
            else
            {
                termNames[taxonomyName] = string.Join(translator.TranslateContext("标签分隔符", "ContentEdit.Label"), list.Select(static t => t.Name));
            }
        }

        return new ContentEditInput
        {
            Title = content.Title,
            Slug = content.Slug,
            Text = "",
            Excerpt = content.Excerpt,
            Status = content.Status == ContentStatus.Scheduled ? ContentStatus.Published : content.Status == ContentStatus.Trashed ? ContentStatus.Draft : content.Status,
            Visibility = content.Status == ContentStatus.Private ? "private" : content.Password is not null ? "password" : "public",
            Password = content.Password,
            Sticky = content.Sticky,
            CommentsOpen = content.CommentsOpen,
            Later = content.Status == ContentStatus.Scheduled,
            PublishedAtLocal = content.PublishedAt is { } at ? clock.Local(at).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : null,
            AuthorId = content.AuthorId,
            ParentId = content.ParentId,
            SortOrder = content.SortOrder,
            Template = content.Template,
            TermIds = termIds,
            TermNames = termNames,
            FeaturedMediaId = content.FeaturedMediaId,
            FeaturedImageUrl = content.FeaturedImageUrl,
            FeaturedImageAlt = content.FeaturedImageAlt,
            Format = content.Type == "post" && current.TryGetValue(PostFormats.Taxonomy, out var formats) && formats.Count > 0
                ? PostFormats.FromSlug(formats[0].Slug) : null,
            Fields = content.Fields,
            Version = content.Version,
        };
    }

    /// <summary>把一批术语拼成嵌套列表：父术语不在这一批里的当顶层，同级按名称（同 WordPress Walker 走一组术语）。</summary>
    /// <param name="items">术语。</param>
    /// <returns>顶层项。</returns>
    internal static IReadOnlyList<ContentEditTermNode> Nest(IReadOnlyList<Term> items)
    {
        var present = items.Select(static t => t.Id).ToHashSet();
        var byParent = items
            .GroupBy(t => t.ParentId is { } parent && present.Contains(parent) ? parent : 0L)
            .ToDictionary(static g => g.Key, static g => g.OrderBy(static t => t.Name, StringComparer.Ordinal).ToList());
        var seen = new HashSet<long>();

        IReadOnlyList<ContentEditTermNode> Build(long parent, int depth)
        {
            if (depth > 100 || !byParent.TryGetValue(parent, out var children))
            {
                return [];
            }

            var nodes = new List<ContentEditTermNode>(children.Count);
            foreach (var child in children)
            {
                if (seen.Add(child.Id))
                {
                    nodes.Add(new ContentEditTermNode(child, Build(child.Id, depth + 1)));
                }
            }

            return nodes;
        }

        var roots = Build(0L, 0).ToList();

        // 成环之类走不到的兜底放在最后
        roots.AddRange(items.Where(t => seen.Add(t.Id)).Select(static t => new ContentEditTermNode(t, [])));
        return roots;
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<long>>> ResolveTermsAsync(ContentTypeDefinition type, Content? existing, ContentEditInput input, ClaimsPrincipal user, List<string> errors, CancellationToken cancellationToken)
    {
        // 通用术语表单只更新显示的分类法，保留专用控件或插件管理的既有关系。
        var result = existing is null ? new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal)
            : new Dictionary<string, IReadOnlyList<long>>(existing.Terms, StringComparer.Ordinal);
        var current = existing is null ? null : await terms.ForContentAsync(existing.Id, cancellationToken);
        foreach (var taxonomy in TaxonomiesOf(type))
        {
            var canAssign = await capabilities.HasAsync(user, Capabilities.Terms(taxonomy.Name, Capabilities.Assign), cancellationToken)
                || await capabilities.HasAsync(user, Capabilities.Terms(taxonomy.Name, Capabilities.Manage), cancellationToken);
            var kept = current is not null && current.TryGetValue(taxonomy.Name, out var list) ? [.. list.Select(static t => t.Id)] : (IReadOnlyList<long>)[];
            if (!canAssign)
            {
                result[taxonomy.Name] = kept;
                continue;
            }

            if (taxonomy.Hierarchical)
            {
                result[taxonomy.Name] = input.TermIds.TryGetValue(taxonomy.Name, out var ids) ? ids : kept;
                continue;
            }

            if (!input.TermNames.TryGetValue(taxonomy.Name, out var names))
            {
                result[taxonomy.Name] = kept;
                continue;
            }

            var canManage = await capabilities.HasAsync(user, Capabilities.Terms(taxonomy.Name, Capabilities.Manage), cancellationToken);
            var resolved = new List<long>();
            foreach (var name in SplitNames(names))
            {
                var term = await terms.FindAsync(taxonomy.Name, slugs.Generate(name), cancellationToken)
                    ?? (await terms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, Search = name, PageSize = 20 }, cancellationToken)).Items.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (term is null)
                {
                    if (!canManage)
                    {
                        errors.Add(translator["ContentEdit.ThereIsNoNamedAndYouDoNotHavePermission", name, localizers.Create(taxonomy.PluginId, string.Empty)[TermListService.Item(taxonomy)].Value].Value);
                        continue;
                    }

                    var created = await terms.SaveAsync(new TermDraft(taxonomy.Name) { Name = name }, cancellationToken);
                    if (created.Vetoed || created.Term is null)
                    {
                        errors.Add(created.Messages.Count > 0 ? created.Messages[0] : translator["ContentEdit.WasNotCreated", name].Value);
                        continue;
                    }

                    term = created.Term;
                }

                if (!resolved.Contains(term.Id))
                {
                    resolved.Add(term.Id);
                }
            }

            result[taxonomy.Name] = resolved;
        }

        return result;
    }

    private async Task<List<NpOption>> ParentOptionsAsync(string type, long? editingId, CancellationToken cancellationToken)
    {
        var query = new ContentQuery
        {
            Types = [type],
            Statuses = [.. ContentStatus.All.Where(static status => status != ContentStatus.Trashed)],
            Order = ContentOrder.TitleAscending,
            PageSize = ContentQuery.MaxPageSize,
        };
        var pages = new List<ContentOutline>();
        for (var page = 1; ; page++)
        {
            var request = query with { Page = page };
            if (contents is IContentOutlineStore outlines)
            {
                var result = await outlines.QueryOutlineAsync(request, cancellationToken);
                pages.AddRange(result.Items);
                if (!result.HasNext)
                    break;
            }
            else
            {
                var result = await contents.QueryAsync(request, cancellationToken);
                pages.AddRange(result.Items.Select(static item => new ContentOutline(item.Id, item.ParentId, item.Type, item.Slug, item.Title)));
                if (!result.HasNext)
                    break;
            }
        }

        var children = pages.ToLookup(static item => item.ParentId ?? 0);
        var seen = new HashSet<long>();
        // 先排除当前页面整条子树，包括祖先已被移入回收站而从根走不到的页面。
        if (editingId is { } id)
        {
            var excluded = new Stack<long>();
            excluded.Push(id);
            while (excluded.TryPop(out var parent))
            {
                if (seen.Add(parent))
                {
                    foreach (var child in children[parent])
                        excluded.Push(child.Id);
                }
            }
        }

        var options = new List<NpOption> { new("", translator["Rows.NoParent"].Value) };
        var pending = new Stack<(ContentOutline Item, int Depth)>();
        foreach (var root in children[0].Reverse())
            pending.Push((root, 0));
        while (pending.TryPop(out var entry))
        {
            if (!seen.Add(entry.Item.Id))
                continue;
            Add(entry.Item, entry.Depth);
            foreach (var child in children[entry.Item.Id].Reverse())
                pending.Push((child, entry.Depth + 1));
        }
        foreach (var orphan in pages.Where(item => seen.Add(item.Id)))
            Add(orphan, 0);
        return options;

        void Add(ContentOutline item, int depth)
        {
            var title = string.IsNullOrEmpty(item.Title) ? translator["PublishPanel.NoTitle"].Value : item.Title;
            options.Add(new NpOption(item.Id.ToString(CultureInfo.InvariantCulture), new string(' ', depth * 3) + title));
        }
    }

    private async Task<ContentEditModel> BuildAsync(
        ContentTypeDefinition type,
        Content? existing,
        ContentEditInput input,
        ClaimsPrincipal user,
        IReadOnlyList<string> errors,
        IReadOnlyDictionary<string, string> fieldErrors,
        ContentEditConflict? conflict,
        IReadOnlyList<string>? denied,
        CancellationToken cancellationToken,
        bool allRevisions = false,
        bool onlyAutosave = false)
    {
        var capabilityType = type.CapabilityType ?? type.Name;
        var canPublish = await capabilities.HasAsync(user, Capabilities.Content(capabilityType, Capabilities.Publish), cancellationToken);
        var canChangeAuthor = type.Supports.HasFlag(ContentFeature.Author) && await capabilities.HasAsync(user, Capabilities.Content(capabilityType, Capabilities.EditOthers), cancellationToken);
        var canDelete = existing is not null && await authorizer.CanAsync(user, ContentOperation.Delete, existing, cancellationToken);

        var statusOptions = new List<NpOption>();
        foreach (var name in new[] { ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Published, ContentStatus.Private })
        {
            if (NeedsPublish(name) && !canPublish)
            {
                continue;
            }

            statusOptions.Add(new NpOption(name, statuses.Find(name) is { } statusDefinition ? localizers.Create(statusDefinition.PluginId, string.Empty)[statusDefinition.Label].Value : name));
        }

        var authors = new List<NpOption>();
        if (canChangeAuthor)
        {
            var page = await users.QueryAsync(new UserQuery().Paged(1, 100), cancellationToken);
            authors.AddRange(page.Items.Select(static u => new NpOption(u.Id.ToString(CultureInfo.InvariantCulture), u.DisplayName)));
        }

        var parents = type.Has(ContentFeature.Hierarchy) ? await ParentOptionsAsync(type.Name, existing?.Id, cancellationToken) : [];

        // 模板（照 WordPress 的 page_template_meta_box）：「默认模板」打头，再是主题给这个类型声明的；一个都没有就不出这一项。
        // 内容现在用的模板不在清单里（换过主题）也列出来（文字就用那个值），免得一保存就把它弄丢
        var templateOptions = new List<NpOption>();
        var templates = await TemplatesAsync(type, cancellationToken);
        var currentTemplate = type.IsPublic && input.Template is { Length: > 0 } named && named != DefaultTemplate ? named : null;
        if (templates.Count > 0 || currentTemplate is not null)
        {
            templateOptions.Add(new NpOption(DefaultTemplate, translator["ContentList.DefaultTemplate"].Value));
            if (currentTemplate is not null && !templates.Any(t => string.Equals(t.Name, currentTemplate, StringComparison.Ordinal)))
            {
                templateOptions.Add(new NpOption(currentTemplate, currentTemplate));
            }

            templateOptions.AddRange(templates.Select(t => new NpOption(t.Name, translator[t.Title].Value)));
        }

        var attachedTaxonomies = TaxonomiesOf(type);
        var hierarchicalNames = new List<string>();
        foreach (var taxonomy in attachedTaxonomies)
        {
            if (taxonomy.Hierarchical)
            {
                // 有默认术语的分类法先确认它在（这个版本之前的站点第一次打开编辑页时补上），再统一批量读取全部候选项。
                if (taxonomy.DefaultTerm is not null)
                {
                    await terms.DefaultAsync(taxonomy.Name, cancellationToken);
                }

                hierarchicalNames.Add(taxonomy.Name);
            }
        }

        var hierarchicalTerms = hierarchicalNames.Count == 0
            ? new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal)
            : await terms.ForTaxonomiesAsync(hierarchicalNames, TermQuery.MaxPageSize, hideEmpty: false, cancellationToken);

        var taxonomyPanels = new List<ContentEditTaxonomy>(attachedTaxonomies.Count);
        foreach (var taxonomy in attachedTaxonomies)
        {
            var canManage = await capabilities.HasAsync(user, Capabilities.Terms(taxonomy.Name, Capabilities.Manage), cancellationToken);
            var canAssign = canManage || await capabilities.HasAsync(user, Capabilities.Terms(taxonomy.Name, Capabilities.Assign), cancellationToken);
            var selected = input.TermIds.TryGetValue(taxonomy.Name, out var ids) ? ids.ToHashSet() : [];
            IReadOnlyList<(Term, int)> tree = [];
            IReadOnlyList<ContentEditTermNode> checklist = [];
            IReadOnlyList<Term> popular = [];
            IReadOnlyList<(string, string, int)> parentOptions = [];
            if (taxonomy.Hierarchical)
            {
                var allItems = hierarchicalTerms.GetValueOrDefault(taxonomy.Name) ?? [];
                tree = TermListService.Arrange(allItems, hierarchical: true);
                checklist = [.. Nest([.. allItems.Where(t => selected.Contains(t.Id))]), .. Nest([.. allItems.Where(t => !selected.Contains(t.Id))])];
                // 仅当存储实现 ITermBatchStore（保证按数据库 (Name, Id) 排序）且未触达上限时，用 LINQ 稳定排序在内存算出热门 Top 10；
                // 满额截断或旧版自定义 ITermStore 回退单独查库，避免遗漏首页之外的热门项或改变旧存储的同名排序语义。
                popular = terms is ITermBatchStore && allItems.Count < TermQuery.MaxPageSize
                    ? [.. allItems.Where(static t => t.Count > 0).OrderByDescending(static t => t.Count).Take(10)]
                    : (await terms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, HideEmpty = true, PageSize = 10, Order = TermOrder.CountDescending }, cancellationToken)).Items;
                parentOptions = TermListService.DropdownOptions(allItems);
            }

            taxonomyPanels.Add(new ContentEditTaxonomy(
                taxonomy,
                canAssign,
                canManage,
                tree,
                selected,
                input.TermNames.TryGetValue(taxonomy.Name, out var names) ? names : "")
            {
                Checklist = checklist,
                Popular = popular,
                ParentOptions = parentOptions,
            });
        }

        (string?, string)? featured = null;
        if (type.Supports.HasFlag(ContentFeature.FeaturedImage))
        {
            if (input.FeaturedMediaId is { } mediaId && await media.GetAsync(mediaId, cancellationToken) is { } item)
            {
                featured = (media.UrlFor(item), string.IsNullOrEmpty(item.Title) ? item.FileName : item.Title);
            }
            else if (InlineImage.IsSafeSource(input.FeaturedImageUrl))
            {
                featured = (input.FeaturedImageUrl, input.FeaturedImageAlt ?? "");
            }
        }

        var revisions = new List<ContentEditRevision>();
        var revisionCount = 0;
        if (existing is not null && denied is null && type.Supports.HasFlag(ContentFeature.Revisions))
        {
            IReadOnlyList<Revision> visible;
            if (onlyAutosave)
            {
                visible = user.GetUserId() is long viewer && await contents.GetAutosaveAsync(existing.Id, viewer, cancellationToken) is { } own ? [own] : [];
            }
            else
            {
                var all = (await contents.RevisionsAsync(existing.Id, includeAutosaves: true, cancellationToken)).OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id).ToList();
                revisionCount = all.Count;
                visible = allRevisions ? all : [.. all.Take(RecentRevisions)];
            }
            var authorIds = visible.Where(static r => r.AuthorId.HasValue).Select(static r => r.AuthorId.GetValueOrDefault()).Distinct().ToArray();
            var authorsById = await users.ForIdsAsync(authorIds, cancellationToken);
            foreach (var revision in visible)
            {
                var revisionAuthor = revision.AuthorId is { } authorId && authorsById.TryGetValue(authorId, out var revisionUser) ? revisionUser.DisplayName : "—";
                revisions.Add(new ContentEditRevision(revision, revision.Kind switch { RevisionKind.Autosave => translator["Content.Autosave"].Value, RevisionKind.Publish => translator["Content.Publish"].Value, _ => translator["PostSummary.Revisions"].Value }, revisionAuthor));
            }
        }

        string? permalinkPrefix = null;
        var permalinkSuffix = "";
        // 固定链接样例：已存在的按它自己的日期 / ID 展开（结构里可能有 %year% 等）；结构里没有别名（「朴素」、只有 %post_id%）就不出别名编辑
        var sample = type.IsPublic ? (existing is null ? permalinks.PermalinkFor(type.Name, "__slug__") : permalinks.PermalinkFor(existing with { Slug = "__slug__" })) : null;
        if (sample?.IndexOf("__slug__", StringComparison.Ordinal) is { } cut and >= 0)
        {
            permalinkPrefix = site.Current.Url.TrimEnd('/') + sample![..cut];
            permalinkSuffix = sample[(cut + "__slug__".Length)..];
        }

        var authorName = (input.AuthorId ?? existing?.AuthorId) is { } author ? (await users.GetAsync(author, cancellationToken))?.DisplayName : null;
        return new ContentEditModel
        {
            Type = type,
            Existing = existing,
            Input = input,
            CanPublish = canPublish,
            CanDelete = canDelete,
            CanChangeAuthor = canChangeAuthor,
            StatusOptions = statusOptions,
            Authors = authors,
            Parents = parents,
            TemplateOptions = templateOptions,
            Taxonomies = taxonomyPanels,
            Featured = featured,
            Errors = errors,
            FieldErrors = fieldErrors,
            Revisions = revisions,
            RevisionCount = revisionCount,
            Conflict = conflict,
            PermalinkPrefix = permalinkPrefix,
            PermalinkSuffix = permalinkSuffix,
            ViewUrl = existing is { Status: ContentStatus.Published } ? permalinks.PermalinkFor(existing) : null,
            PreviewUrl = existing is null ? null : ContentPreview.Path(existing.Id),
            AuthorName = authorName,
            Locale = string.IsNullOrEmpty(existing?.Locale) ? site.Current.Locale : existing!.Locale,
            SavedAt = existing?.UpdatedAt,
            StatusBadge = existing is null ? null : ContentListService.DescribeStatus(existing.Status, translator) is { } described ? (described.Label, described.Tone) : (statuses.Find(existing.Status) is { } badgeDefinition ? localizers.Create(badgeDefinition.PluginId, string.Empty)[badgeDefinition.Label].Value : existing.Status, NpTone.Success),
            InTrash = existing?.Status == ContentStatus.Trashed,
            Denied = denied,
        };
    }
}
