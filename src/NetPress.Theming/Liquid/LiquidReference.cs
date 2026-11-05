using NetPress.Theming.Views;

namespace NetPress.Theming.Liquid;

/// <summary>Liquid 参考里一项的种类。</summary>
public enum LiquidEntryKind
{
    /// <summary>过滤器：<c>{{ x | name }}</c>。</summary>
    Filter,

    /// <summary>标签：<c>{% name %}</c>。</summary>
    Tag,

    /// <summary>块标签：<c>{% name %}…{% endname %}</c>。</summary>
    Block,
}

/// <summary>一个核心过滤器或标签。</summary>
/// <param name="Name">名字。</param>
/// <param name="Kind">种类。</param>
/// <param name="Syntax">写法示例。</param>
/// <param name="Summary">说明（代码用反引号）。</param>
/// <param name="WordPress">对应的 WordPress 模板函数；没有为 <see langword="null"/>。</param>
public sealed record LiquidEntry(string Name, LiquidEntryKind Kind, string Syntax, string Summary, string? WordPress = null);

/// <summary>模板里的一个顶层变量。</summary>
/// <param name="Name">变量名。</param>
/// <param name="Type">值的类型（视图类型或基元）。</param>
/// <param name="Summary">说明。</param>
/// <param name="View">值是视图类型时那个类型（参考里展开它的成员）；基元、字典为 <see langword="null"/>。</param>
public sealed record LiquidVariable(string Name, string Type, string Summary, Type? View = null);

/// <summary>视图类型上不是公开属性、而是另行登记给模板的成员（如 <c>content.body</c>）。</summary>
/// <param name="Name">模板里的名字。</param>
/// <param name="Type">值的类型。</param>
/// <param name="Summary">说明。</param>
public sealed record LiquidMember(string Name, string Type, string Summary);

/// <summary>
/// 核心 Liquid 扩展的参考表（16「模板能看到什么」）：顶层变量、核心过滤器与标签。命令行 <c>docs reference</c> 生成的 Liquid 参考读它，
/// 测试核对表里每一项都真的登记了（Fluid 自带的过滤器——<c>date</c>、<c>upcase</c> 之类——不在表里，见 Fluid 文档）。
/// 加核心过滤器或标签时在这里补一行，否则测试会挂。
/// </summary>
public static class LiquidReference
{
    /// <summary>页面模板的顶层变量（<c>FluidPageRenderer</c> 放进去的）。</summary>
    public static IReadOnlyList<LiquidVariable> Variables { get; } =
    [
        new("site", "SiteView", "站点：名称、描述、基址、语言、时区、隐私政策页地址。", typeof(SiteView)),
        new("request", "RequestView", "这次请求：地址、页码、条件标志（`is_singular`、`is_archive`、`is_date_archive`、`is_attachment`……，相当于 WordPress 的条件标签）、当前术语 / 作者 / 日期、`body_class`。", typeof(RequestView)),
        new("content", "ContentView", "单页时的当前内容；列表页没有。`content.body` 第一次访问才渲染区块树。", typeof(ContentView)),
        new("contents", "ContentView[]", "主查询的结果（列表页的文章；单页时是那一条）。", typeof(ContentView)),
        new("pagination", "PaginationView", "列表页的分页；单页与 404 没有。", typeof(PaginationView)),
        new("theme", "ThemeView", "当前主题：ID、版本、选项（`theme.options.x`）、样式变体。", typeof(ThemeView)),
        new("user", "UserView", "当前访客；匿名时 `is_authenticated` 为假。`{{ user | can: 'edit', content }}` 查能力。", typeof(UserView)),
        new("menus", "字典：位置 → MenuItemView[]", "各菜单位置上挂的菜单项树；一般用 `{% menu 'primary' %}` 输出。", typeof(MenuItemView)),
        new("comments", "CommentView[]", "本页可见评论（已通过及获准查看的本人待审，按讨论设置排序、分页、嵌套）。", typeof(CommentView)),
        new("comment_pagination", "PaginationView", "评论的分页（`?cpage=`）；没分页时为空。", typeof(PaginationView)),
        new("show_avatars", "bool", "「讨论」设置里的「显示头像」。"),
        new("comment_form", "字典", "评论表单：`enabled`（评论模块启用）、`action`、`open`、`require_login`、`require_name_email`、`login_url`、`moderation`（刚提交、待审）、`parent_id` / `reply_to` / `cancel_url`（回复某条时）。"),
        new("page", "字典", "端点自己渲染的页面（账户页之类）交给模板的数据，如登录页的错误提示。"),
        new("csrf_token", "string", "防伪令牌（脚本发写请求时放进 `X-CSRF-Token` 头）。"),
        new("csrf_field", "Html", "防伪令牌的隐藏输入框，放进自己写的表单里；也可以用 `{% csrf %}`。"),
        new("csp_nonce", "string", "这次请求的 CSP 随机数（内联脚本的 `nonce`）。"),
    ];

    /// <summary>核心过滤器（主题与插件都能用；插件自己的经 <c>shell.Liquid.Filter</c> 登记，不在这里）。</summary>
    public static IReadOnlyList<LiquidEntry> Filters { get; } =
    [
        new("t", LiquidEntryKind.Filter, "{{ '还没有评论。' | t }}", "按本次请求的语言查主题的翻译表（`locales/{语言}.json`），主题没有的查核心翻译表（后台与核心模板共用的 PO），再没有原样输出。", "__()"),
        new("permalink", LiquidEntryKind.Filter, "{{ item | permalink }}", "内容的固定链接（同 `item.url`）。", "get_permalink()"),
        new("excerpt", LiquidEntryKind.Filter, "{{ text | excerpt: 120 }}", "去掉标签后按字符截断（缺省 120 个字），超出加省略号。", "wp_trim_words()"),
        new("word_count", LiquidEntryKind.Filter, "{{ content.body | word_count }}", "字数：中日韩每个字算一个，其余按空白分词；HTML 先去标签。"),
        new("reading_time", LiquidEntryKind.Filter, "{{ content.body | reading_time: 300 }}", "阅读分钟数（向上取整、至少 1）；参数是每分钟字数，缺省 300。"),
        new("slugify", LiquidEntryKind.Filter, "{{ title | slugify }}", "按站点的 slug 生成器转成 slug（中文缺省保留）。", "sanitize_title()"),
        new("json", LiquidEntryKind.Filter, "{{ content.fields | json }}", "把值（基元、列表、字典、字段值）序列化成 JSON 字符串。", "wp_json_encode()"),
        new("asset_url", LiquidEntryKind.Filter, "{{ 'images/logo.svg' | asset_url }}", "主题 `assets/` 下文件的公开地址（带版本、长期缓存；子主题优先）。", "get_theme_file_uri()"),
        new("image_url", LiquidEntryKind.Filter, "{{ content.featured_image | image_url: 'medium' }}", "图片某个尺寸的地址；那一档没生成时给原图。", "wp_get_attachment_image_url()"),
        new("image_tag", LiquidEntryKind.Filter, "{{ image | image_tag: 'card', loading: 'lazy', class: 'cover' }}", "`<img>`：带宽高与替代文本，可加 `loading` / `class` / `decoding` / `sizes` / `fetchpriority`；尺寸没生成时用原图。", "wp_get_attachment_image()"),
        new("can", LiquidEntryKind.Filter, "{% if user | can: 'edit', content %}", "按当前访客的身份做资源授权：`'edit'` / `'delete'` / `'publish'` 等配一条内容，或 `'create'` 配一个类型名。", "current_user_can()"),
    ];

    /// <summary>核心标签（插件自己的经 <c>shell.Liquid.Tag</c> 登记，不在这里）。</summary>
    public static IReadOnlyList<LiquidEntry> Tags { get; } =
    [
        new("head", LiquidEntryKind.Tag, "{% head %}", "放在 `<head>` 里：标题、meta、canonical、令牌 CSS、主题样式表、排队的样式，以及 `Render.Head` 钩子的输出。", "wp_head()"),
        new("footer", LiquidEntryKind.Tag, "{% footer %}", "放在 `</body>` 前：排队的脚本与 import map，以及 `Render.Footer` 钩子的输出。", "wp_footer()"),
        new("asset", LiquidEntryKind.Tag, "{% asset 'handle' %}", "在模板里排队一个登记过的资源（样式、脚本或模块）。", "wp_enqueue_style() / wp_enqueue_script()"),
        new("paginate", LiquidEntryKind.Tag, "{% paginate %}", "列表页的「上一页 / 下一页」。", "the_posts_pagination()"),
        new("menu", LiquidEntryKind.Tag, "{% menu 'primary' %}", "某个位置上的菜单：`<nav class=\"np-menu\">` 里的 `<ul class=\"menu\">`，每项的类名照 WordPress 的 Walker_Nav_Menu；位置没挂菜单就是空容器。", "wp_nav_menu()"),
        new("region", LiquidEntryKind.Tag, "{% region 'footer-widgets' %}", "主题声明的区域：用户在后台放进去的区块，经 `Render.Region` 钩子。", "dynamic_sidebar()"),
        new("blocks", LiquidEntryKind.Tag, "{% blocks content.body %} / {% blocks 'pattern:hero' %}", "渲染一棵区块树：内容正文、JSON 字面量或样板。"),
        new("query", LiquidEntryKind.Tag, "{% query type: 'post', term: 'category:tech', order: 'published', limit: 3 as latest %}", "在模板里另起一次内容查询，结果放进变量：`type(s)` / `status` / `search` / `author` / `parent` / `term(s)` / `where`（字段条件）/ `order`（`title` 为标题升序，`title_desc` 为标题降序）/ `limit`（最多 50）/ `page` / `exclude`。", "new WP_Query()"),
        new("csrf", LiquidEntryKind.Tag, "{% csrf %}", "防伪令牌的隐藏输入框（同 `{{ csrf_field }}`）。", "wp_nonce_field()"),
        new("form", LiquidEntryKind.Block, "{% form 'contact' %}…{% endform %}", "插件经 `shell.Forms` 登记的前台表单：输出 `<form>`（方法、地址、类名照登记），里面带防伪令牌；没登记时只留一行注释。"),
    ];

    /// <summary>模板能看到的视图类型（成员按 snake_case 暴露；架构规则只放行这些）。</summary>
    public static IReadOnlyList<Type> ViewTypes => [.. ThemeRuntime.ViewTypes];

    /// <summary>某个视图类型上另行登记给模板的成员（公开属性之外的）。</summary>
    /// <param name="view">视图类型。</param>
    /// <returns>成员；没有为空。</returns>
    public static IReadOnlyList<LiquidMember> ComputedMembers(Type view) =>
        view == typeof(ContentView)
            ? [new("body", "Html", "正文 HTML：第一次访问才渲染区块树（经 `Content.Body` 过滤），列表里不输出正文就一块都不渲染；密码保护且没输对密码时是密码表单。")]
            : [];
}
