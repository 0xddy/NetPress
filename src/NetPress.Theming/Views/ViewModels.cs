using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Theming.Liquid;

namespace NetPress.Theming.Views;

// 专为模板设计的视图模型（16「模板能看到什么」）。规则：只暴露视图类型、基元、字典和列表；不暴露实体、服务、数据库。
// 成员名按 snake_case 暴露（FeaturedImage → featured_image）。架构测试锁住这些规则。

/// <summary><c>site</c>：名称、描述、URL、语言、时区。</summary>
public sealed class SiteView
{
    /// <summary>站点名。</summary>
    public required string Name { get; init; }

    /// <summary>描述。</summary>
    public string? Description { get; init; }

    /// <summary>本次渲染的基址（默认主域名；开关打开时随请求）。</summary>
    public required string Url { get; init; }

    /// <summary>区域性。</summary>
    public required string Locale { get; init; }

    /// <summary>时区。</summary>
    public required string TimeZone { get; init; }

    /// <summary>站点在媒体库中选定的 Logo。</summary>
    public ImageView? Logo { get; init; }

    /// <summary>浏览器标签页和主屏幕快捷方式使用的站点图标。</summary>
    public ImageView? Icon { get; init; }

    /// <summary>隐私政策页的地址（「隐私」设置里选了并已发布才有）。</summary>
    public string? PrivacyPolicyUrl { get; init; }
}

/// <summary><c>request</c>：当前 URL、页码、条件标志、body_class。</summary>
public sealed class RequestView
{
    /// <summary>当前 URL（路径 + 查询串）。</summary>
    public required string Url { get; init; }

    /// <summary>路径。</summary>
    public required string Path { get; init; }

    /// <summary>页码。</summary>
    public int Page { get; init; } = 1;

    /// <summary>是否单页。</summary>
    public bool IsSingular { get; init; }

    /// <summary>是否归档（类型归档或术语归档）。</summary>
    public bool IsArchive { get; init; }

    /// <summary>是否术语归档。</summary>
    public bool IsTermArchive { get; init; }

    /// <summary>是否作者归档。</summary>
    public bool IsAuthorArchive { get; init; }

    /// <summary>是否日期归档（<c>is_date()</c>）。</summary>
    public bool IsDateArchive { get; init; }

    /// <summary>是否附件页（媒体的单页，<c>is_attachment()</c>）。</summary>
    public bool IsAttachment { get; init; }

    /// <summary>是否首页。</summary>
    public bool IsFrontPage { get; init; }

    /// <summary>是不是「阅读」设置里选的文章页（文章列表）。</summary>
    public bool IsPostsPage { get; init; }

    /// <summary>是否搜索。</summary>
    public bool IsSearch { get; init; }

    /// <summary>是否 404。</summary>
    public bool Is404 { get; init; }

    /// <summary>内容类型（单页或归档）。</summary>
    public string? ContentType { get; init; }

    /// <summary>slug（单页）。</summary>
    public string? Slug { get; init; }

    /// <summary>搜索词。</summary>
    public string? Search { get; init; }

    /// <summary>分类法（术语归档）。</summary>
    public string? Taxonomy { get; init; }

    /// <summary>当前术语（术语归档）。</summary>
    public TermView? Term { get; init; }

    /// <summary>当前作者（作者归档）。</summary>
    public AuthorView? Author { get; init; }

    /// <summary>当前的年 / 月 / 日（日期归档）。</summary>
    public DateArchiveView? Date { get; init; }

    /// <summary><c>&lt;body&gt;</c> 的 class。</summary>
    public required string BodyClass { get; init; }
}

/// <summary><c>content</c> / <c>contents[]</c>：一条内容。标题、摘要经过过滤器；正文在被访问时才渲染区块树并经 <c>Content.Body</c>。</summary>
public sealed class ContentView
{
    private readonly Content _content;
    private readonly IHooks _hooks;
    private readonly IBlockRenderer _blocks;
    private Html? _body;
    private Dictionary<string, object?>? _fields;

    private readonly string _excerpt;

    internal ContentView(Content content, IHooks hooks, IBlockRenderer blocks, string? url)
    {
        _content = content;
        _hooks = hooks;
        _blocks = blocks;
        Url = url ?? "#";
        Title = hooks.Apply(ContentHooks.Title.For(content.Type), content.Title, content.Ref);
        _excerpt = content.Excerpt is null ? "" : hooks.Apply(ContentHooks.Excerpt.For(content.Type), content.Excerpt, content.Ref);
    }

    /// <summary>ID。</summary>
    public long Id => _content.Id;

    /// <summary>对外 UID。</summary>
    public string Uid => _content.Uid.ToString("D");

    /// <summary>类型。</summary>
    public string Type => _content.Type;

    /// <summary>文章形式，如 quote；文章没有形式时为 standard，其他类型为空。</summary>
    public string? Format { get; internal set; }

    /// <summary>状态。</summary>
    public string Status => _content.Status;

    /// <summary>slug。</summary>
    public string Slug => _content.Slug;

    /// <summary>标题（已过 <c>Content.Title</c>）。</summary>
    public string Title { get; }

    /// <summary>固定链接。</summary>
    public string Url { get; }

    /// <summary>摘要（已过 <c>Content.Excerpt</c>）；没有为空字符串。</summary>
    /// <summary>摘要；密码保护且没输密码时是那句「此内容受密码保护…」（同 WordPress）。</summary>
    public string Excerpt => Protected ? ContentPassword.ProtectedExcerpt : _excerpt;

    /// <summary>置顶。</summary>
    public bool Sticky => _content.Sticky;

    /// <summary>设了密码且这次请求还没输对：正文、摘要、评论都不该出。</summary>
    public bool Protected { get; internal set; }

    /// <summary>前台的密码表单（锁着时 <c>content.body</c> 输出的就是它；模板也可以自己放）。</summary>
    public Html PasswordForm { get; internal set; } = Html.Empty;

    /// <summary>发布时间。</summary>
    public DateTimeOffset? PublishedAt => _content.PublishedAt;

    /// <summary>发布时间的别名（<c>content.date</c>）。</summary>
    public DateTimeOffset? Date => _content.PublishedAt ?? _content.CreatedAt;

    /// <summary>最后更新时间。</summary>
    public DateTimeOffset UpdatedAt => _content.UpdatedAt;

    /// <summary>区域性。</summary>
    public string Locale => _content.Locale;

    /// <summary>用户指定的模板。</summary>
    public string? Template => _content.Template;

    /// <summary>父内容 ID。</summary>
    public long? ParentId => _content.ParentId;

    /// <summary>字段值。</summary>
    public Dictionary<string, object?> Fields => _fields ??= _content.Fields.ToDictionary(static f => f.Key, static f => JsonValues.ToObject(f.Value), StringComparer.Ordinal);

    /// <summary>特色图；没有为 <see langword="null"/>。</summary>
    public ImageView? FeaturedImage { get; internal set; }

    /// <summary>附件页上这条媒体的文件（<c>content.attachment</c>）；不是媒体为 <see langword="null"/>。</summary>
    public AttachmentView? Attachment { get; internal set; }

    /// <summary>已通过的评论数。</summary>
    public int CommentCount { get; internal set; }

    /// <summary>该类型是否开放评论。</summary>
    public bool CommentsOpen { get; internal set; }

    /// <summary>作者；没有作者或作者已删除为 <see langword="null"/>。</summary>
    public AuthorView? Author { get; internal set; }

    /// <summary>底层内容，给过滤器（<c>can</c>）用；模板看不到。</summary>
    internal Content Model => _content;

    /// <summary>术语：分类法 → 术语列表（<c>content.terms.category</c>）。</summary>
    public Dictionary<string, List<TermView>> Terms { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 正文 HTML（模板里的 <c>content.body</c>）：第一次访问才渲染区块树并经 <c>Content.Body</c>，列表投影不碰它就一块都不渲染。
    /// 由 <c>ThemeRuntime</c> 登记成 Fluid 的异步成员访问器，所以区块走的是 <see cref="IBlockRenderer.RenderAsync"/>，
    /// Liquid 模板与异步渲染器都能用，不用同步等异步。
    /// </summary>
    /// <param name="page">本次请求的页面上下文；区块模板的 <c>{% asset %}</c> 与取消令牌从它来。</param>
    /// <param name="editorDocument">渲染供作者查看的完整正文，保留区块样式和正文分页两侧的内容。</param>
    /// <returns>HTML。</returns>
    internal async ValueTask<Html> BodyAsync(PageContext? page, bool editorDocument = false)
    {
        if (Protected)
        {
            return PasswordForm;
        }

        if (_body is { } ready)
        {
            return ready;
        }

        // 正文是 core/post-content 的内容：钩在正文上的区块插到开头或末尾
        var options = BlockContexts.For(_content.Ref, page, preview: editorDocument, model: _content) with { HookAnchor = BlockHookAnchors.PostContent };
        var ct = page?.CancellationToken ?? CancellationToken.None;
        Html html;
        if (editorDocument && page is not null)
        {
            var result = await _blocks.RenderDocumentAsync(_content.Body, options, ct).ConfigureAwait(false);
            foreach (var style in result.Styles)
                page.Assets.Queue.AddInlineStyle(style);
            html = result.Html;
        }
        else
        {
            html = await _blocks.RenderAsync(_content.Body, options, ct).ConfigureAwait(false);
        }
        return _body ??= _hooks.Apply(ContentHooks.Body.For(_content.Type), html, _content.Ref);
    }

    /// <summary>是否已经渲染过正文（懒加载验证用）。</summary>
    public bool BodyRendered => _body is not null;
}

/// <summary><c>pagination</c>：列表页的分页信息。</summary>
public sealed class PaginationView
{
    /// <summary>页码。</summary>
    public int Page { get; init; } = 1;

    /// <summary>总页数。</summary>
    public int TotalPages { get; init; }

    /// <summary>总条数。</summary>
    public int Total { get; init; }

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; }

    /// <summary>是否有上一页。</summary>
    public bool HasPrevious => Page > 1;

    /// <summary>是否有下一页。</summary>
    public bool HasNext => Page < TotalPages;

    /// <summary>上一页 URL。</summary>
    public string? PrevUrl { get; init; }

    /// <summary>下一页 URL。</summary>
    public string? NextUrl { get; init; }
}

/// <summary><c>theme</c>：主题选项与元数据。</summary>
public sealed class ThemeView
{
    /// <summary>主题 ID；无主题时为空字符串。</summary>
    public required string Id { get; init; }

    /// <summary>显示名。</summary>
    public required string Name { get; init; }

    /// <summary>版本。</summary>
    public required string Version { get; init; }

    /// <summary>选项：清单默认值叠上后台（API / 命令行）保存的值。</summary>
    public required Dictionary<string, object?> Options { get; init; }

    /// <summary>选中的风格变体 ID；用主题默认为 <see langword="null"/>。</summary>
    public string? Variation { get; init; }

    /// <summary>菜单位置：位置名 → 显示名。</summary>
    public required Dictionary<string, string> Menus { get; init; }

    /// <summary>区域：名 → 标签。</summary>
    public Dictionary<string, string> Regions { get; init; } = new(StringComparer.Ordinal);

    /// <summary>支持的特性。</summary>
    public required List<string> Supports { get; init; }
}

/// <summary>作者。</summary>
public sealed class AuthorView
{
    /// <summary>用户 ID。</summary>
    public required long Id { get; init; }

    /// <summary>显示名。</summary>
    public required string DisplayName { get; init; }

    /// <summary>slug。</summary>
    public required string Slug { get; init; }

    /// <summary>作者页 URL。</summary>
    public required string Url { get; init; }

    /// <summary>简介。</summary>
    public string? Bio { get; init; }
}

/// <summary>术语。</summary>
public sealed class TermView
{
    /// <summary>术语 ID。</summary>
    public required long Id { get; init; }

    /// <summary>名称。</summary>
    public required string Name { get; init; }

    /// <summary>slug。</summary>
    public required string Slug { get; init; }

    /// <summary>分类法。</summary>
    public required string Taxonomy { get; init; }

    /// <summary>归档 URL；分类法不公开时为空字符串。</summary>
    public required string Url { get; init; }

    /// <summary>描述。</summary>
    public string? Description { get; init; }

    /// <summary>挂着的已发布内容数。</summary>
    public int Count { get; init; }

    /// <summary>父术语 ID。</summary>
    public long? ParentId { get; init; }

    /// <summary>字段值。</summary>
    public required Dictionary<string, object?> Fields { get; init; }
}

/// <summary><c>user</c>：当前访客。匿名时 <see cref="IsAuthenticated"/> 为假；<c>{{ user | can: 'edit', content }}</c> 查能力。</summary>
public sealed class UserView
{
    /// <summary>是否已登录。</summary>
    public bool IsAuthenticated { get; init; }

    /// <summary>用户 ID；匿名为 <see langword="null"/>。</summary>
    public long? Id { get; init; }

    /// <summary>登录名；匿名为空字符串。</summary>
    public string UserName { get; init; } = "";

    /// <summary>显示名；匿名为空字符串。</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>slug。</summary>
    public string Slug { get; init; } = "";

    /// <summary>角色。</summary>
    public List<string> Roles { get; init; } = [];

    /// <summary>作者页 URL；匿名为空字符串。</summary>
    public string Url { get; init; } = "";
}

/// <summary>图片。</summary>
public sealed class ImageView
{
    /// <summary>媒体 ID。</summary>
    public required long Id { get; init; }

    /// <summary>原图 URL。</summary>
    public required string Url { get; init; }

    /// <summary>替代文本。</summary>
    public required string Alt { get; init; }

    /// <summary>说明。</summary>
    public string? Caption { get; init; }

    /// <summary>宽。</summary>
    public int Width { get; init; }

    /// <summary>高。</summary>
    public int Height { get; init; }

    /// <summary>类型。</summary>
    public string MimeType { get; init; } = "";

    /// <summary>各尺寸的 URL（只有已生成的派生文件）；<c>image_url: 'card'</c> 没有对应尺寸时回退到原图。</summary>
    public Dictionary<string, string> Sizes { get; init; } = new(StringComparer.Ordinal);
}

/// <summary><c>request.date</c>：日期归档的范围。</summary>
public sealed class DateArchiveView
{
    /// <summary>年。</summary>
    public required int Year { get; init; }

    /// <summary>月（1–12）；只按年时为 <see langword="null"/>。</summary>
    public int? Month { get; init; }

    /// <summary>日；只按年或月时为 <see langword="null"/>。</summary>
    public int? Day { get; init; }

    /// <summary>按站点区域性写出来的标题，如「2026年10月」。</summary>
    public required string Label { get; init; }

    /// <summary>这个归档的地址（第一页）。</summary>
    public required string Url { get; init; }

    /// <summary>所在年份归档的地址（月 / 日归档的面包屑用）。</summary>
    public required string YearUrl { get; init; }

    /// <summary>所在月份归档的地址；只按年时为 <see langword="null"/>。</summary>
    public string? MonthUrl { get; init; }
}

/// <summary><c>content.attachment</c>：附件页上媒体的文件信息（WordPress 的 <c>wp_get_attachment_*</c>）。</summary>
public sealed class AttachmentView
{
    /// <summary>媒体 ID。</summary>
    public required long Id { get; init; }

    /// <summary>文件地址（原件）。</summary>
    public required string Url { get; init; }

    /// <summary>上传时的文件名。</summary>
    public required string FileName { get; init; }

    /// <summary>MIME 类型。</summary>
    public required string MimeType { get; init; }

    /// <summary>字节数。</summary>
    public long Size { get; init; }

    /// <summary>是否图片。</summary>
    public bool IsImage { get; init; }

    /// <summary>替代文本。</summary>
    public string Alt { get; init; } = "";

    /// <summary>说明。</summary>
    public string? Caption { get; init; }

    /// <summary>宽（图片）。</summary>
    public int Width { get; init; }

    /// <summary>高（图片）。</summary>
    public int Height { get; init; }

    /// <summary>各尺寸的地址（只有已生成的派生文件）。</summary>
    public Dictionary<string, string> Sizes { get; init; } = new(StringComparer.Ordinal);

    /// <summary>「上传至」的那条内容的 ID（WordPress 附件的 <c>post_parent</c>）；没挂为 <see langword="null"/>。</summary>
    public long? ParentId { get; init; }

    /// <summary>父内容的地址（已发布且公开才有）。</summary>
    public string? ParentUrl { get; init; }

    /// <summary>父内容的标题。</summary>
    public string? ParentTitle { get; init; }
}

/// <summary><c>menus.{位置}[]</c>：一个菜单项，地址已解析，子项成树。</summary>
public sealed class MenuItemView
{
    /// <summary>菜单项 ID。</summary>
    public required long Id { get; init; }

    /// <summary>标签。</summary>
    public required string Label { get; init; }

    /// <summary>地址；自定义项为 <see langword="null"/>。</summary>
    public string? Url { get; init; }

    /// <summary>种类：content / term / url / custom。</summary>
    public required string Kind { get; init; }

    /// <summary>指向的对象（WordPress 的 <c>menu-item-object-*</c>）：内容项是内容类型名、术语项是分类法名、其余是 <c>custom</c>。</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:标识符包含类型名称", Justification = "模板里叫 item.object，同 WordPress 菜单项的 object")]
    public string Object { get; init; } = "custom";

    /// <summary>title 属性（原样；<c>{% menu %}</c> 只在它和标签不同时输出）。</summary>
    public string TitleAttribute { get; init; } = "";

    /// <summary>在新标签页中打开链接。</summary>
    public bool OpenInNewTab { get; init; }

    /// <summary>CSS 类（空格分隔、已清洗）。</summary>
    public string CssClasses { get; init; } = "";

    /// <summary>链接关系（XFN，空格分隔、已清洗；不含自动加的 <c>privacy-policy</c>）。</summary>
    public string Rel { get; init; } = "";

    /// <summary>描述（纯文本；<c>{% menu %}</c> 不输出，同 WordPress 的经典菜单）。</summary>
    public string Description { get; init; } = "";

    /// <summary>是否当前页。</summary>
    public bool IsCurrent { get; init; }

    /// <summary>直接子项里有当前页，或单篇（不分层的内容类型，如文章）时指向它所属的分层术语（如分类）的项（WordPress 的 <c>current-menu-parent</c>）。</summary>
    public bool IsCurrentParent { get; init; }

    /// <summary>子孙里有当前页（WordPress 的 <c>current-menu-ancestor</c>）。</summary>
    public bool IsCurrentAncestor { get; init; }

    /// <summary>
    /// WordPress 的 <c>current-{x}-ancestor</c> 里的 x：单篇（不分层的内容类型）时，指向它所属的分层术语或这些术语的祖先术语的项为内容类型名（如 <c>post</c>）；
    /// 分层分类法的术语归档时，指向当前术语的祖先术语的项为分类法名（如 <c>category</c>）。其余为 <see langword="null"/>。
    /// </summary>
    public string? CurrentObjectAncestor { get; init; }

    /// <summary>WordPress 的 <c>current-{x}-parent</c> 里的 x：单篇（不分层的内容类型）时，指向它所属的分层术语的项为内容类型名，其余为 <see langword="null"/>。</summary>
    public string? CurrentObjectParent { get; init; }

    /// <summary>指向首页：「阅读」里选的静态首页，或地址就是站点首页（WordPress 的 <c>menu-item-home</c>）。</summary>
    public bool IsHome { get; init; }

    /// <summary>指向「隐私」设置里选的隐私政策页（WordPress 的 <c>menu-item-privacy-policy</c> 与 <c>rel="privacy-policy"</c>）。</summary>
    public bool IsPrivacyPolicy { get; init; }

    /// <summary>子项。</summary>
    public List<MenuItemView> Children { get; init; } = [];

    /// <summary>字段值。</summary>
    public required Dictionary<string, object?> Fields { get; init; }
}

/// <summary><c>comments[]</c>：单页上一条已通过的评论与它的回复。</summary>
public sealed class CommentView
{
    /// <summary>当前访问者获准查看的本人待审评论；其他待审评论不会进入视图。</summary>
    public bool IsPending { get; init; }
    /// <summary>评论 ID。</summary>
    public required long Id { get; init; }

    /// <summary>回复的评论 ID。</summary>
    public long? ParentId { get; init; }

    /// <summary>作者显示名。</summary>
    public required string AuthorName { get; init; }

    /// <summary>是否登录用户发的。</summary>
    public bool IsByUser { get; init; }

    /// <summary>作者填的网址（登录用户取账户的「站点」）；没有为 <see langword="null"/>。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>作者头像的地址；关了头像、或者是访客（头像由主题给默认图）时为 <see langword="null"/>。</summary>
    public string? AvatarUrl { get; init; }

    /// <summary>正文（受限 HTML，已清洗）。</summary>
    public required Html Body { get; init; }

    /// <summary>发表时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>层数，顶层为 1。</summary>
    public int Depth { get; init; } = 1;

    /// <summary>还能回复这条（层数没到「讨论」设置的嵌套上限）。</summary>
    public bool CanReply { get; init; }

    /// <summary>回复这条的地址（<c>?replytocom=</c>，同 WordPress）；<see cref="CanReply"/> 为假时是 <see langword="null"/>。</summary>
    public string? ReplyUrl { get; init; }

    /// <summary>回复。</summary>
    public List<CommentView> Replies { get; init; } = [];
}

/// <summary>某条内容的评论区：本页的顶级评论（含回复）、分页、头像开关与「正在回复」。</summary>
public sealed class CommentsView
{
    /// <summary>本页含当前访问者获准查看的本人待审评论。</summary>
    public bool HasPending { get; init; }
    /// <summary>空评论区。</summary>
    public static CommentsView Empty { get; } = new();

    /// <summary>本页的顶级评论（模板里的 <c>comments</c>）。</summary>
    public List<CommentView> Items { get; init; } = [];

    /// <summary>分页（模板里的 <c>comment_pagination</c>）；没开分页为 <see langword="null"/>。</summary>
    public PaginationView? Pagination { get; init; }

    /// <summary>显示头像（模板里的 <c>show_avatars</c>）。</summary>
    public bool ShowAvatars { get; init; }

    /// <summary>必须登录才能评论。</summary>
    public bool RequireLogin { get; init; }

    /// <summary>评论者必须填名字和邮箱。</summary>
    public bool RequireNameEmail { get; init; }

    /// <summary>嵌套上限，1 为不嵌套。</summary>
    public int ThreadDepth { get; init; } = 1;

    /// <summary>「取消回复」回到的地址（当前内容的当前评论页）。</summary>
    public string CancelReplyUrl { get; init; } = "";

    /// <summary>正在回复的评论（<c>?replytocom=</c> 指到的那条，必须是本页的、层数还够）；不是回复为 <see langword="null"/>。</summary>
    public CommentView? ReplyTo { get; init; }
}

/// <summary>JSON 值到模板可见对象的转换：字符串、数字、布尔、空、列表、字典。</summary>
public static class JsonValues
{
    /// <summary>转换。</summary>
    /// <param name="element">JSON 值。</param>
    /// <returns>基元、列表或字典。</returns>
    public static object? ToObject(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var integer) ? integer : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => element.EnumerateArray().Select(ToObject).ToList(),
        JsonValueKind.Object => element.EnumerateObject().ToDictionary(static p => p.Name, static p => ToObject(p.Value), StringComparer.Ordinal),
        _ => null,
    };
}
