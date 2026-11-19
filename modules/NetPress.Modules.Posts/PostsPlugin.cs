using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Modules.Posts;

/// <summary>
/// 文章与页面：两种核心内容类型；分类与标签：两个核心分类法。正文过滤器（智能引号、嵌入展开）随后续阶段加入。
/// 用户样板（42 第 2 周）：内容类型 <see cref="PatternContent.Type"/> 与分类法 <see cref="PatternContent.CategoryTaxonomy"/>，
/// 相当于 WordPress 核心的 <c>wp_block</c> 与 <c>wp_pattern_category</c>，后台在「外观 → 样板」。
/// </summary>
public sealed class PostsPlugin : Plugin
{
    /// <summary>文章类型名。</summary>
    public const string PostType = "post";

    /// <summary>页面类型名。</summary>
    public const string PageType = "page";

    /// <summary>分类（分层）。</summary>
    public const string CategoryTaxonomy = "category";

    /// <summary>标签（扁平）。</summary>
    public const string TagTaxonomy = "tag";

    /// <summary>默认分类的 slug（同 WordPress）。</summary>
    public const string UncategorizedSlug = "uncategorized";

    /// <summary>默认分类在各站点语言里的名字（WordPress 各语言包里的译法）；没列出的语言用中文「未分类」。</summary>
    private static readonly Dictionary<string, string> UncategorizedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh-TW"] = "未分類",  // i18n: ignore
        ["zh-HK"] = "未分類",  // i18n: ignore
        ["en"] = "Uncategorized",
        ["en-GB"] = "Uncategorised",
        ["ja"] = "未分類",  // i18n: ignore
        ["ko"] = "미분류",
        ["de"] = "Allgemein",
        ["fr"] = "Non classé",
        ["es"] = "Sin categoría",
    };

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 文章：固定链接 /{slug}，出现在首页列表；没有单独的归档页（首页就是）
        shell.ContentTypes.Add(PostType, t => t
            .Label(I18n.Mark("Linkoptions.Posts"))
            .ItemLabel(I18n.Mark("PostsPlugin.PostSingular"))
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Excerpt | ContentFeature.FeaturedImage | ContentFeature.Revisions | ContentFeature.Comments | ContentFeature.Author | ContentFeature.Sticky | ContentFeature.CustomFields | ContentFeature.EditorNotes)
            .Admin(icon: "posts", order: 10, newLabel: I18n.Mark("PostsPlugin.AddNewPost"))
            .Public("/{slug}", showOnFrontPage: true));

        // 页面：同样 /{slug}，分层、可排序，不进首页列表；只有管理员与编辑能写（作者、投稿者默认没有页面的能力）
        shell.ContentTypes.Add(PageType, t => t
            .Label(I18n.Mark("Linkoptions.Pages"))
            .ItemLabel(I18n.Mark("PostsPlugin.PageSingular"))
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.FeaturedImage | ContentFeature.Revisions | ContentFeature.Comments | ContentFeature.Hierarchy | ContentFeature.Ordering | ContentFeature.Author | ContentFeature.CustomFields | ContentFeature.EditorNotes)
            .Capabilities(authors: [], contributors: [])
            .Admin(icon: "pages", order: 20)
            .Public("/{slug}"));

        // 分类：分层，归档在 /category/{slug}；标签：扁平，归档在 /tag/{slug}；都只挂在文章上。
        // 名字照 WordPress 中文版：分类法叫「分类目录」，短语里说「分类」（添加分类、所有分类）；总有一个默认分类「未分类」（slug uncategorized），
        // 文章没选分类就进它，它不能删（设置 → 撰写里可以换成别的分类）
        shell.Taxonomies.Add(CategoryTaxonomy, t => t
            .Label(I18n.Mark("QueryPanel.Categories"))
            .ItemLabel(I18n.Mark("CreatePatternDialog.Category"))
            .Hierarchical()
            .Public("category")
            .For(PostType)
            .DefaultTerm(UncategorizedSlug, "未分类", UncategorizedNames));  // i18n: ignore
        shell.Taxonomies.Add(TagTaxonomy, t => t.Label(I18n.Mark("QueryPanel.Tag")).Public("tag").For(PostType));
        shell.Taxonomies.Add(PostFormats.Taxonomy, t => t.Label(I18n.Mark("PostsPlugin.PostFormats")).Public("type").HideFromAdmin().For(PostType));

        // 样板：正文就是区块树，只用区块编辑器；不上前台。同步状态照 WordPress 的 wp_pattern_sync_status，缺省同步；
        // 投稿者不能建（同步样板一改处处变），作者能建自己的
        shell.ContentTypes.Add(NavigationContent.Type, t => t
            .Label(I18n.Mark("CommandPalette.Navigation"))
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Revisions)
            .Internal().Capabilities(authors: [], contributors: []).Admin(show: false).BlockEditorOnly());
        shell.Hooks.Filter(AuthHooks.RequiredCapabilities, static (required, args) =>
        {
            if (args.ContentType is NavigationOverlayTemplate.Type or TemplatePartContent.Type)
                return [Capabilities.SiteThemes];
            if (args.ContentType != NavigationContent.Type)
                return required;
            if (args.Operation == ContentOperation.Read && args.Content is { } menu &&
                (menu.IsPublished || (menu.AuthorId is { } author && author == args.User.GetUserId())))
            {
                return [];
            }
            return [Capabilities.SiteThemes];
        }, id: "navigation-overlay-theme-access");
        shell.Hooks.On(ContentHooks.Saving.For(NavigationOverlayTemplate.Type), static (saving, context) =>
        {
            var draft = saving.Draft;
            if (!draft.Fields.TryGetValue(NavigationOverlayTemplate.ThemeField, out var theme) || theme.ValueKind != JsonValueKind.String ||
                !draft.Fields.TryGetValue(NavigationOverlayTemplate.SlugField, out var slug) || slug.ValueKind != JsonValueKind.String ||
                NavigationOverlayTemplate.ResolveSlug(slug.GetString(), theme.GetString()) is not { } name || name != slug.GetString() ||
                draft.Slug != NavigationOverlayTemplate.StorageSlug(theme.GetString()!, name))
            {
                var translator = context.Services.GetRequiredService<IStringLocalizer>();
                saving.Veto(translator["Navigation.InvalidTemplateIdentity"].Value);
            }
            return ValueTask.CompletedTask;
        }, id: "navigation-overlay-identity");
        shell.ContentTypes.Add(NavigationOverlayTemplate.Type, t => t
            .Label(I18n.Mark("Navigation.OverlayTemplateTitle"))
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Revisions)
            .Fields(fields =>
            {
                foreach (var name in new[] { NavigationOverlayTemplate.ThemeField, NavigationOverlayTemplate.SlugField })
                    fields.Add(new FieldDefinition { Name = name, Label = name, Type = FieldTypes.Text, Required = true, Indexed = true });
            })
            .Internal().Capabilities(authors: [], contributors: []).Admin(show: false).BlockEditorOnly());
        shell.Hooks.On(ContentHooks.Saving.For(TemplatePartContent.Type), static (saving, context) =>
        {
            var draft = saving.Draft;
            if (!TemplatePartContent.HasValidIdentity(draft) || saving.Before is { } before && before.Slug != draft.Slug)
            {
                var translator = context.Services.GetRequiredService<IStringLocalizer>();
                saving.Veto(translator["Navigation.InvalidTemplateIdentity"].Value);
            }
            return ValueTask.CompletedTask;
        }, id: "template-part-identity");
        shell.ContentTypes.Add(TemplatePartContent.Type, t => t
            .Label(I18n.Mark("Navigation.TemplatePart"))
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Revisions | ContentFeature.Author)
            .Fields(fields =>
            {
                foreach (var name in new[] { TemplatePartContent.ThemeField, TemplatePartContent.SlugField, TemplatePartContent.AreaField })
                    fields.Add(new FieldDefinition { Name = name, Label = name, Type = FieldTypes.Text, Required = true, Indexed = true });
            })
            .Internal().Capabilities(authors: [], contributors: []).Admin(show: false).BlockEditorOnly());
        shell.ContentTypes.Add(PatternContent.Type, t => t
            .Label(I18n.Mark("PostsPlugin.Pattern"))
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Revisions | ContentFeature.Author)
            .Internal()
            .Fields(f => f.Add(new FieldDefinition
            {
                Name = PatternContent.SyncStatusField,
                Label = I18n.Mark("PostsPlugin.Synced"),
                Type = FieldTypes.Select,
                Required = true,
                Indexed = true,
                Description = I18n.Mark("PostsPlugin.EditASyncedPatternOnceAndEveryPlaceThatUses"),
                Settings = JsonSerializer.SerializeToElement(
                    new SelectSettings
                    {
                        Options = [PatternContent.Synced, PatternContent.Unsynced],
                        Labels = new Dictionary<string, string>(StringComparer.Ordinal) { [PatternContent.Synced] = I18n.Mark("PostsPlugin.Synced"), [PatternContent.Unsynced] = I18n.Mark("PostsPlugin.NotSynced") },
                    },
                    FieldJsonContext.Default.SelectSettings),
                Default = JsonSerializer.SerializeToElement(PatternContent.Synced, FieldJsonContext.Default.String),
            }))
            .Capabilities(contributors: [])
            .Admin(icon: "layout", order: 30, newLabel: I18n.Mark("PostsPlugin.AddNewPattern"))
            .AdminParent(AdminMenuIds.Appearance)
            .BlockEditorOnly());
        shell.Taxonomies.Add(PatternContent.CategoryTaxonomy, t => t.Label(I18n.Mark("PostsPlugin.PatternCategories")).ItemLabel(I18n.Mark("CreatePatternDialog.Category")).Internal().For(PatternContent.Type));

        // 列表照 WordPress 的样板页：多一列同步状态，可按同步 / 不同步筛
        shell.Admin.Lists.For(PatternContent.Type, list => list
            .Computed(PatternContent.SyncStatusField, I18n.Mark("PostsPlugin.SyncStatus"), static cell =>
            {
                var translator = cell.Services.GetRequiredService<IStringLocalizer>();
                return ValueTask.FromResult<string?>(PatternContent.IsSynced(cell.Content) ? translator["PostsPlugin.Synced"].Value : translator["PostsPlugin.NotSynced"].Value);
            }, order: 10)
            .Filter(PatternContent.Synced, I18n.Mark("PostsPlugin.Synced"), static (query, _) => query.WhereField(PatternContent.SyncStatusField, FieldOp.Equal, PatternContent.Synced))
            .Filter(PatternContent.Unsynced, I18n.Mark("PostsPlugin.NotSynced"), static (query, _) => query.WhereField(PatternContent.SyncStatusField, FieldOp.Equal, PatternContent.Unsynced)));
    }
}
