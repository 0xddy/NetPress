using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Localization;
using NetPress.Rendering;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>
/// 区块编辑页（照 WordPress 的块编辑器外壳，43 号计划）的页面数据：后台把 REST 拿不到或不该再取一次的东西一次写进
/// <c>&lt;script type="application/json" id="np-editor-data"&gt;</c>——内容类型、能力、作者、模板、分类法、站点设置、几个地址、元框。
/// 文章本身由前端走 REST 读写。形状与 <c>client/editor/src/app/data.ts</c> 的 <c>EditorPageData</c> 一致。
/// </summary>
public static class BlockEditorPage
{
    /// <summary>页面数据那个 script 的 id。</summary>
    public const string DataId = "np-editor-data";

    /// <summary>元框表单的 id。</summary>
    public const string MetaBoxesId = "np-meta-boxes";

    internal static IReadOnlyList<FieldDefinition> MetaBoxFields(ContentTypeDefinition type, bool existing) =>
        existing && type.Name == PatternContent.Type
            ? [.. type.Fields.Where(static field => field.Name != PatternContent.SyncStatusField)]
            : type.Fields;

    /// <summary>页面数据的输入。</summary>
    /// <param name="Model">编辑页数据。</param>
    /// <param name="Site">站点。</param>
    /// <param name="Formats">常规设置里的日期 / 时间格式与一周起始。</param>
    /// <param name="TimeZone">站点时区（IANA 或 Windows id）。</param>
    /// <param name="CanUnfilteredHtml">能写不过滤的 HTML。</param>
    /// <param name="NewerAutosave">比内容新的自动保存修订 ID；没有为 <see langword="null"/>。</param>
    /// <param name="CanManagePatterns">能管理样板（右上角菜单「管理区块样板」）。</param>
    /// <param name="PostFormats">当前主题为文章提供的非标准形式。</param>
    /// <param name="ImageDefaultSize">站点媒体设置中的默认图片尺寸。</param>
    /// <param name="CanSwitchEditor">当前用户能切换到经典编辑器。</param>
    /// <param name="SiteEditorReturn">从站点设计工作区进入时使用的已验证返回地址。</param>
    /// <param name="PostsPerPage">阅读设置中的每页篇数。</param>
    public sealed record Input(
        ContentEditModel Model,
        SiteInfo Site,
        GeneralSettings Formats,
        string TimeZone,
        bool CanUnfilteredHtml,
        long? NewerAutosave,
        bool CanManagePatterns,
        IReadOnlyList<string>? PostFormats = null,
        string ImageDefaultSize = "large",
        bool CanSwitchEditor = false,
        string? SiteEditorReturn = null,
        int PostsPerPage = 10)
    {
        /// <summary>编辑当前文章所用模板的入口。</summary>
        public bool CanUseContentTemplate { get; init; }

        /// <summary>服务器已保存的模板显示偏好，为空时可恢复旧浏览器偏好。</summary>
        public bool? ShowContentTemplate { get; init; }

        /// <summary>该页面的访客地址由文章列表占用。</summary>
        public bool PostsPage { get; init; }

        internal JsonArray? EditorPanels { get; init; }
        internal bool? HasMetaBoxFields { get; init; }
    }

    internal static JsonArray? Panels(IReadOnlyList<ContentEditorPanel> panels, ContentTypeDefinition type,
        IReadOnlyList<PluginContext> plugins, AdminContext admin)
    {
        if (panels.Count == 0)
            return null;
        var result = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var panel in panels)
        {
            var id = $"{panel.PluginId}/{panel.Id}";
            if (!seen.Add(id) || AdminModuleUrls.Resolve(panel.Module, panel.PluginId, plugins) is not { } module)
                continue;
            var fields = new JsonArray([.. panel.Fields.Where(name => type.Field(name) is not null)
                .Distinct(StringComparer.Ordinal).Select(static name => (JsonNode?)JsonValue.Create(name))]);
            result.Add(new JsonObject
            {
                ["id"] = id,
                ["title"] = admin.Localize(panel.PluginId, panel.Title),
                ["module"] = module,
                ["style"] = AdminModuleUrls.Resolve(panel.Style, panel.PluginId, plugins),
                ["prePublishModule"] = AdminModuleUrls.Resolve(panel.PrePublishModule, panel.PluginId, plugins),
                ["fields"] = fields,
                ["data"] = panel.Data is { } data ? JsonNode.Parse(data.GetRawText()) : null,
            });
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>内容类型支持的功能（前端用的名字）。</summary>
    /// <param name="type">内容类型。</param>
    /// <returns>如 <c>title</c>、<c>body</c>、<c>excerpt</c>。</returns>
    public static IReadOnlyList<string> Supports(ContentTypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var names = new List<string>();
        foreach (var (feature, name) in Features)
        {
            if (type.Has(feature))
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static readonly (ContentFeature Feature, string Name)[] Features =
    [
        (ContentFeature.Title, "title"),
        (ContentFeature.Body, "body"),
        (ContentFeature.Excerpt, "excerpt"),
        (ContentFeature.FeaturedImage, "featuredImage"),
        (ContentFeature.Revisions, "revisions"),
        (ContentFeature.Comments, "comments"),
        (ContentFeature.CustomFields, "customFields"),
        (ContentFeature.EditorNotes, "editorNotes"),
        (ContentFeature.Hierarchy, "hierarchy"),
        (ContentFeature.Ordering, "ordering"),
        (ContentFeature.Author, "author"),
        (ContentFeature.Sticky, "sticky"),
    ];

    /// <summary>写页面数据（JSON，已按嵌进 script 的要求转义 &lt; &gt; &amp;）。</summary>
    /// <param name="input">输入。</param>
    /// <param name="translator">当前请求的翻译器。</param>
    /// <param name="admin">当前请求的模块翻译上下文。</param>
    /// <returns>JSON 文本。</returns>
    public static string Write(Input input, IStringLocalizer translator, AdminContext admin)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(translator);
        var m = input.Model;
        var type = m.Type;
        var id = m.Existing?.Id;
        var taxonomies = new JsonArray();
        foreach (var panel in m.Taxonomies)
        {
            var taxonomy = new JsonObject
            {
                ["name"] = panel.Taxonomy.Name,
                ["label"] = admin.Localize(panel.Taxonomy.PluginId, TermListService.Label(panel.Taxonomy)),
                ["itemLabel"] = admin.Localize(panel.Taxonomy.PluginId, TermListService.Item(panel.Taxonomy)),
                ["hierarchical"] = panel.Taxonomy.Hierarchical,
                ["canCreate"] = panel.CanManage,
            };
            if (panel.Taxonomy.Hierarchical)
            {
                taxonomy["terms"] = Terms(panel);
                taxonomy["defaultTermId"] = panel.Taxonomy.DefaultTerm is { } fallback
                    ? panel.Tree.FirstOrDefault(t => string.Equals(t.Term.Slug, fallback.Slug, StringComparison.Ordinal)).Term?.Id
                    : null;
            }

            taxonomies.Add(taxonomy);
        }

        var templates = new JsonArray();
        foreach (var option in m.TemplateOptions)
        {
            templates.Add(new JsonObject { ["value"] = option.Value, ["label"] = option.Label });
        }

        var authors = new JsonArray();
        var selectedAuthor = m.Input.AuthorId ?? m.Existing?.AuthorId;
        var includesAuthor = false;
        if (m.CanChangeAuthor)
        {
            foreach (var option in m.Authors)
            {
                if (long.TryParse(option.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var authorId))
                {
                    authors.Add(new JsonObject { ["id"] = authorId, ["name"] = option.Label });
                    includesAuthor |= authorId == selectedAuthor;
                }
            }
        }

        if (!includesAuthor && selectedAuthor is { } selectedId)
        {
            authors.Add(new JsonObject { ["id"] = selectedId, ["name"] = m.AuthorName ?? $"#{selectedId.ToString(CultureInfo.InvariantCulture)}" });
        }

        var supports = new JsonArray();
        foreach (var name in Supports(type))
        {
            supports.Add(name);
        }

        var basePath = id is { } existingId ? AdminPaths.ContentEdit(type.Name, existingId) : AdminPaths.ContentNew(type.Name);
        var workspace = type.Name switch
        {
            "page" => AdminPaths.SiteEditorReturn(input.SiteEditorReturn),
            PatternContent.Type => AdminPaths.PatternWorkspaceReturn(input.SiteEditorReturn),
            _ => null,
        };
        var data = new JsonObject
        {
            ["preferenceScope"] = $"{input.Site.Url}|{admin.Principal.GetUserId()}",
            ["type"] = new JsonObject
            {
                ["name"] = type.Name,
                ["label"] = type.Name switch
                {
                    "post" => translator.TranslateContext("内容单项", "BlockEditorPage.Post"),
                    "page" => translator.TranslateContext("内容单项", "BlockEditorPage.Page"),
                    PatternContent.Type => translator.TranslateContext("内容单项", "BlockEditorPage.Pattern"),
                    "region" => translator.TranslateContext("内容单项", "BlockEditorPage.Region"),
                    _ => admin.Localize(type.PluginId, type.Label),
                },
                ["icon"] = type.Icon,
                ["supports"] = supports,
                ["defaultCommentsOpen"] = m.Existing is null ? m.Input.CommentsOpen : null,
                ["defaultPostFormat"] = m.Existing is null ? m.Input.Format : null,
                ["postFormats"] = type.Name == "post" ? FormatArray(input.PostFormats) : new JsonArray(),
            },
            ["contentId"] = id,
            ["canUseContentTemplate"] = input.CanUseContentTemplate,
            ["contentTemplateTheme"] = input.CanUseContentTemplate ? admin.Descriptor.Theme : null,
            ["showContentTemplate"] = input.ShowContentTemplate,
            ["postsPage"] = input.PostsPage,
            ["panels"] = input.EditorPanels,
            ["can"] = new JsonObject
            {
                ["publish"] = m.CanPublish,
                ["delete"] = m.CanDelete,
                ["editOthers"] = m.CanChangeAuthor,
                ["unfilteredHtml"] = input.CanUnfilteredHtml,
            },
            ["taxonomies"] = taxonomies,
            ["templates"] = templates,
            ["authors"] = authors,
            ["parents"] = type.Has(ContentFeature.Hierarchy) ? Parents(m) : null,
            ["permalink"] = m.PermalinkPrefix is { } prefix
                ? new JsonObject { ["prefix"] = prefix, ["suffix"] = m.PermalinkSuffix }
                : null,
            ["site"] = new JsonObject
            {
                ["name"] = input.Site.Name,
                ["url"] = input.Site.Url,
                ["dateFormat"] = input.Formats.DateFormat,
                ["timeFormat"] = input.Formats.TimeFormat,
                ["timeZone"] = IanaZone(input.TimeZone),
                ["weekStart"] = (int)input.Formats.WeekStart,
                ["postFormats"] = FormatArray(input.PostFormats),
                ["postsPerPage"] = input.PostsPerPage,
                ["imageDefaultSize"] = input.ImageDefaultSize,
            },
            ["urls"] = new JsonObject
            {
                ["list"] = workspace ?? (type.Name == NavigationContent.Type ? AdminPaths.SiteEditorNavigation : AdminPaths.ContentList(type.Name)),
                ["new"] = WithWorkspace(AdminPaths.ContentNew(type.Name)),
                ["edit"] = WithWorkspace(AdminPaths.ContentEdit(type.Name, 0).Replace("/0", "/{id}", StringComparison.Ordinal)),
                ["classic"] = input.CanSwitchEditor ? basePath + "?editor=classic" : null,
                ["samplePermalink"] = Endpoints.ContentEditEndpoints.SamplePermalinkPath,
                ["revisions"] = type.Has(ContentFeature.Revisions) ? AdminPaths.ContentRevisions(type.Name, 0).Replace("/0/", "/{id}/", StringComparison.Ordinal) : null,
                ["patterns"] = input.CanManagePatterns ? AdminPaths.PatternWorkspace : null,
            },
            ["newerAutosave"] = id is { } autosaveOf && input.NewerAutosave is { } revisionId
                ? new JsonObject
                {
                    ["revisionId"] = revisionId,
                    ["url"] = AdminPaths.ContentRevisions(type.Name, autosaveOf) + "?revision=" + revisionId.ToString(CultureInfo.InvariantCulture),
                }
                : null,
            ["metaBoxes"] = (input.HasMetaBoxFields ?? (MetaBoxFields(type, id is not null).Count > 0))
                ? new JsonObject
                {
                    ["title"] = translator["AuditWriter.Field"].Value,
                    ["selector"] = "#" + MetaBoxesId,
                    ["parseUrl"] = Endpoints.ContentEditEndpoints.FieldsPath,
                }
                : null,
        };
        if (workspace is not null)
            data["siteEditor"] = true;
        return data.ToJsonString();

        string WithWorkspace(string url) => workspace is null ? url
            : QueryHelpers.AddQueryString(url + "?editor=block", "siteEditorBack", workspace);
    }

    /// <summary>区域编辑页（42 第 4 周）的页面数据：同一个外壳，文档栏「区域名 · 区域」，右上「保存」走区域的 REST。</summary>
    /// <param name="model">区域编辑页数据。</param>
    /// <param name="site">站点。</param>
    /// <param name="formats">常规设置。</param>
    /// <param name="timeZone">站点时区。</param>
    /// <param name="canUnfilteredHtml">能写不过滤的 HTML。</param>
    /// <param name="translator">当前请求的翻译器。</param>
    /// <param name="imageDefaultSize">站点媒体设置中的默认图片尺寸。</param>
    /// <param name="postFormats">当前主题为文章提供的非标准形式。</param>
    /// <param name="postsPerPage">阅读设置中的每页篇数。</param>
    /// <returns>JSON 文本。</returns>
    public static string WriteRegion(RegionEditModel model, SiteInfo site, GeneralSettings formats, string timeZone, bool canUnfilteredHtml, IStringLocalizer translator, string imageDefaultSize = "large",
        IReadOnlyList<string>? postFormats = null, int postsPerPage = 10)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(translator);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(formats);
        var list = AdminPaths.Regions(model.ThemeId);
        var data = new JsonObject
        {
            ["type"] = new JsonObject { ["name"] = "region", ["label"] = translator.TranslateContext("内容单项", "BlockEditorPage.Region"), ["icon"] = "layout", ["supports"] = new JsonArray() },
            ["contentId"] = null,
            ["can"] = new JsonObject { ["publish"] = true, ["delete"] = false, ["editOthers"] = false, ["unfilteredHtml"] = canUnfilteredHtml },
            ["taxonomies"] = new JsonArray(),
            ["templates"] = new JsonArray(),
            ["authors"] = new JsonArray(),
            ["site"] = new JsonObject
            {
                ["name"] = site.Name,
                ["url"] = site.Url,
                ["dateFormat"] = formats.DateFormat,
                ["timeFormat"] = formats.TimeFormat,
                ["timeZone"] = timeZone,
                ["weekStart"] = (int)formats.WeekStart,
                ["postFormats"] = FormatArray(postFormats),
                ["postsPerPage"] = postsPerPage,
                ["imageDefaultSize"] = imageDefaultSize,
            },
            ["urls"] = new JsonObject
            {
                ["list"] = list,
                ["new"] = list,
                ["edit"] = AdminPaths.RegionEdit(model.ThemeId, model.Region),
                ["classic"] = null,
                ["revisions"] = null,
                ["patterns"] = null,
            },
            ["newerAutosave"] = null,
            ["metaBoxes"] = null,
            ["region"] = new JsonObject
            {
                ["theme"] = model.ThemeId,
                ["themeName"] = model.ThemeName,
                ["name"] = model.Region,
                ["label"] = translator[model.Label].Value,
                ["apiPath"] = $"/admin/themes/{Uri.EscapeDataString(model.ThemeId)}/regions/{Uri.EscapeDataString(model.Region)}",
                ["saved"] = model.Saved is not null,
                ["defaultBody"] = model.Saved is null && model.Default is { } fallback ? JsonNode.Parse(fallback.ToJson()) : null,
            },
        };
        return data.ToJsonString();
    }

    private static JsonArray FormatArray(IReadOnlyList<string>? formats) =>
        new([.. (formats ?? []).Select(static format => (JsonNode?)format)]);

    /// <summary>浏览器认的时区名：Windows 时区名换成 IANA（<c>China Standard Time</c> → <c>Asia/Shanghai</c>），本来就是 IANA 的原样。</summary>
    /// <param name="id">时区。</param>
    /// <returns>IANA 时区名。</returns>
    public static string IanaZone(string id) =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;

    /// <summary>分层分类法的全部术语（勾选列表）。</summary>
    private static JsonArray Terms(ContentEditTaxonomy panel)
    {
        var terms = new JsonArray();
        foreach (var (term, _) in panel.Tree)
        {
            terms.Add(new JsonObject { ["id"] = term.Id, ["name"] = term.Name, ["parentId"] = term.ParentId });
        }

        return terms;
    }

    /// <summary>父级候选：编辑页的父级下拉（已按树排好，文字前面用空格缩进）拆成 ID、标题、层数。</summary>
    private static JsonArray Parents(ContentEditModel model)
    {
        var parents = new JsonArray();
        foreach (var option in model.Parents)
        {
            if (!long.TryParse(option.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parentId))
            {
                continue;
            }

            var title = option.Label.TrimStart(' ');
            parents.Add(new JsonObject
            {
                ["id"] = parentId,
                ["title"] = title,
                ["depth"] = (option.Label.Length - title.Length) / 3,
            });
        }

        return parents;
    }
}
