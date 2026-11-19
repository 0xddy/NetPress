using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Blocks;

/// <summary>
/// 区块定义（相当于 WordPress 的 <c>block.json</c> + <c>register_block_type</c>）：名字、标题、分类、图标、属性 schema、内容模型、
/// supports、约束、缓存声明、渲染方式、编辑模块。插件在 <c>Configure</c> 里用 <c>shell.Blocks.Add(name, b =&gt; …)</c> 登记，
/// 或在包里放 <c>blocks/{name}/block.json</c>；核心区块也是同一种定义。服务端按它校验与渲染，编辑器按它生成控件。
/// </summary>
public sealed record BlockDefinition
{
    /// <summary>区块名：<c>命名空间/名字</c>，小写字母开头；命名空间可含小写字母、数字、点、连字符，名字只能含小写字母、数字、连字符。核心是 <c>core/…</c>，插件用自己的插件 ID 做命名空间（如 <c>netpress.samples.events/event-card</c>）。</summary>
    public required string Name { get; init; }

    /// <summary>显示名。</summary>
    public required string Title { get; init; }

    /// <summary>一句话说明（插入器里显示）。</summary>
    public string? Description { get; init; }

    /// <summary>插入器里的分类（<see cref="BlockCategories"/> 或插件自定义）。</summary>
    public string Category { get; init; } = BlockCategories.Text;

    /// <summary>图标名（规范图标集）。</summary>
    public string Icon { get; init; } = "code";

    /// <summary>插入器里的关键词（搜索用）。</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>属性结构的版本：结构变了就加一，配 <see cref="Migrate"/> 把旧属性升上来。</summary>
    public int Version { get; init; } = 1;

    /// <summary>属性 schema（按声明顺序，输出 JSON 时也按这个顺序）。</summary>
    public IReadOnlyList<BlockAttributeDefinition> Attributes { get; init; } = [];

    /// <summary>内容模型：决定编辑器里的节点形状与存储里 <c>children</c> 的用法。</summary>
    public BlockContent Content { get; init; } = BlockContent.None;

    /// <summary>通用能力：对齐、颜色、间距、锚点、自定义类。</summary>
    public BlockSupports Supports { get; init; } = BlockSupports.None;

    /// <summary>只能出现在这些父区块里（空表示任意位置）。</summary>
    public IReadOnlyList<string> Parent { get; init; } = [];

    /// <summary>必须位于这些区块的后代中；允许中间嵌套容器，空表示无祖先限制。</summary>
    public IReadOnlyList<string> Ancestor { get; init; } = [];

    /// <summary>向子区块提供的上下文键：同名属性的值往下传（相当于 WordPress block.json 的 <c>providesContext</c>）。渲染器自己渲染子区块时还能另给（见 <see cref="RendersChildren"/>）。</summary>
    public IReadOnlyList<string> ProvidesContext { get; init; } = [];

    /// <summary>从父区块取的上下文键（相当于 <c>usesContext</c>）：声明用——编辑器预览与文档按它说明区块要什么；渲染时上下文整份下传，常用键见 <see cref="BlockContextKeys"/>。</summary>
    public IReadOnlyList<string> UsesContext { get; init; } = [];

    /// <summary>
    /// 渲染器自己渲染子区块：管线不先渲染子区块（<see cref="BlockRenderContext.Children"/> 为空），渲染器调
    /// <see cref="BlockRenderContext.RenderChildrenAsync"/>，可以换上下文渲染多次——查询循环的文章模板就是每篇文章渲染一遍。
    /// </summary>
    public bool RendersChildren { get; init; }

    /// <summary>区块级缓存声明；<see langword="null"/> 表示不缓存。</summary>
    public BlockCache? Cache { get; init; }

    /// <summary>渲染方式。</summary>
    public BlockRender Render { get; init; } = BlockRender.None;

    /// <summary>编辑模块（ES 模块，相对插件 <c>wwwroot</c>）；空表示编辑界面由属性 schema 自动生成 + 服务端预览。</summary>
    public string? Editor { get; init; }

    /// <summary>前台样式表（相对插件 <c>wwwroot</c>），区块出现时进资源队列。</summary>
    public string? Style { get; init; }

    /// <summary>编辑器里的样式表（相对插件 <c>wwwroot</c>）。</summary>
    public string? EditorStyle { get; init; }

    /// <summary>前台交互模块（相对插件 <c>wwwroot</c>），只在区块出现时加载。</summary>
    public string? ViewModule { get; init; }

    /// <summary>变体：同一区块的预设属性组合，插入器里显示为独立条目。</summary>
    public IReadOnlyList<BlockVariation> Variations { get; init; } = [];

    /// <summary>属性迁移：读取时发现存储里的版本低于 <see cref="Version"/> 就调用，参数是属性对象与存储里的版本，返回升级后的属性。</summary>
    public Func<JsonObject, int, JsonObject>? Migrate { get; init; }

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";

    /// <summary>
    /// 区块钩子：锚点区块名 → 位置。渲染时这个区块自动插到每个锚点的前 / 后 / 第一个子 / 最后一个子（锚点上记着忽略的不插），
    /// 锚点 <see cref="BlockHookAnchors.PostContent"/> 表示整篇正文的开头或末尾。相当于 WordPress <c>block.json</c> 的 <c>blockHooks</c>。
    /// </summary>
    public IReadOnlyDictionary<string, BlockHookPosition> BlockHooks { get; init; } = new Dictionary<string, BlockHookPosition>(StringComparer.Ordinal);

    /// <summary>按名字找属性。</summary>
    /// <param name="name">属性名。</param>
    /// <returns>属性；没有为 <see langword="null"/>。</returns>
    public BlockAttributeDefinition? Attribute(string name)
    {
        foreach (var attribute in Attributes)
        {
            if (string.Equals(attribute.Name, name, StringComparison.Ordinal))
            {
                return attribute;
            }
        }

        return null;
    }
}

/// <summary>区块钩子的位置（相对锚点区块）。</summary>
public enum BlockHookPosition
{
    /// <summary>锚点前面（同级）。</summary>
    Before,

    /// <summary>锚点后面（同级）。</summary>
    After,

    /// <summary>锚点里的第一个子区块（锚点要能放子区块）。</summary>
    FirstChild,

    /// <summary>锚点里的最后一个子区块。</summary>
    LastChild,
}

/// <summary>区块钩子约定的锚点。</summary>
public static class BlockHookAnchors
{
    /// <summary>整篇正文（相当于 WordPress 的 <c>core/post-content</c>）：<see cref="BlockHookPosition.Before"/> / <see cref="BlockHookPosition.FirstChild"/> 在正文开头，<see cref="BlockHookPosition.After"/> / <see cref="BlockHookPosition.LastChild"/> 在正文末尾。</summary>
    public const string PostContent = "core/post-content";
}

/// <summary>插入器里的核心分类。</summary>
public static class BlockCategories
{
    /// <summary>文本。</summary>
    public const string Text = "text";

    /// <summary>媒体。</summary>
    public const string Media = "media";

    /// <summary>设计（版面）。</summary>
    public const string Design = "design";

    /// <summary>小部件（插件区块的缺省分类）。</summary>
    public const string Widgets = "widgets";

    /// <summary>嵌入。</summary>
    public const string Embed = "embed";

    /// <summary>主题（文章标题、日期、查询循环这类按当前内容或查询出数据的区块；同 WordPress 的 <c>theme</c> 分类）。</summary>
    public const string Theme = "theme";
}

/// <summary>核心约定的区块上下文键。顶层上下文由渲染方给（主题渲染正文时是当前内容），查询循环给每篇文章换一份。</summary>
public static class BlockContextKeys
{
    /// <summary>当前内容的 ID（<see langword="long"/>；WordPress 的 <c>postId</c>）。</summary>
    public const string ContentId = "contentId";

    /// <summary>当前内容的类型名（<see langword="string"/>；WordPress 的 <c>postType</c>）。</summary>
    public const string ContentType = "contentType";

    /// <summary>当前内容的引用（<see cref="Contents.ContentRef"/>）。</summary>
    public const string ContentRef = "contentRef";

    /// <summary>当前内容的快照（<see cref="Contents.Content"/>）；查询循环与编辑器预览用它传递已读取或尚未保存的内容。</summary>
    public const string Content = "netpress.content";

    /// <summary>评论模板当前评论的 ID（<see langword="long"/>；优先于文章或指定用户上下文）。</summary>
    public const string CommentId = "commentId";

    /// <summary>当前评论的快照（<see cref="Comments.Comment"/>），避免模板子块重复读取已查询的评论。</summary>
    public const string Comment = "netpress.comment";

    /// <summary>查询循环的查询（<see cref="Contents.ContentQuery"/>，<c>core/query</c> 给它的子区块；WordPress 的 <c>query</c>）。</summary>
    public const string Query = "query";

    /// <summary>预览独立查询时显示的页码；访客页仍按请求分页。</summary>
    public const string QueryPreviewPage = "queryPreviewPage";

    /// <summary>以只读样板缩略图投影动态块的编辑占位（<see langword="bool"/>）。</summary>
    public const string PatternThumbnail = "netpress.patternThumbnail";

    /// <summary>本次编辑器预览的部件名称及正文（<see cref="KeyValuePair{TKey,TValue}"/>，键为 <see langword="string"/>，值为 <see cref="BlockTree"/>）。</summary>
    public const string TemplatePartDraft = "netpress.templatePartDraft";

    /// <summary>模板部件的只读区块预览可生成编辑器占位（<see langword="bool"/>）。</summary>
    public const string TemplatePartPreview = "netpress.templatePartPreview";

    /// <summary>分类项查询的原生设置对象（<see cref="JsonElement"/>）。</summary>
    public const string TermQuery = "termQuery";

    /// <summary>当前术语 ID（<see langword="long"/>）。</summary>
    public const string TermId = "termId";

    /// <summary>当前术语的分类法名。</summary>
    public const string Taxonomy = "taxonomy";

    /// <summary>当前术语快照（<see cref="Contents.Taxonomies.Term"/>），供模板子块复用。</summary>
    public const string Term = "netpress.term";
}

/// <summary>属性类型：JSON Schema 子集 + CMS 专用类型。</summary>
public enum BlockAttributeType
{
    /// <summary>字符串（JSON 里叫 <c>string</c>）。</summary>
    Text,

    /// <summary>整数（JSON 里叫 <c>integer</c>）。</summary>
    WholeNumber,

    /// <summary>数值。</summary>
    Number,

    /// <summary>布尔。</summary>
    Boolean,

    /// <summary>枚举（取值见 <see cref="BlockAttributeDefinition.Values"/>）。</summary>
    Enum,

    /// <summary>数组（JSON 里叫 <c>array</c>；元素类型见 <see cref="BlockAttributeDefinition.Items"/>）。</summary>
    List,

    /// <summary>对象（JSON 里叫 <c>object</c>；不校验内部）。</summary>
    Record,

    /// <summary>行内富文本：受限 HTML 字符串，保存时按白名单清洗。</summary>
    RichText,

    /// <summary>媒体引用（媒体 ID）。</summary>
    Media,

    /// <summary>内容引用（ID，目标见 <see cref="BlockAttributeDefinition.To"/>，如 <c>content:event</c>）。</summary>
    Ref,

    /// <summary>颜色：主题调色板的槽名。</summary>
    Color,

    /// <summary>地址。</summary>
    Url,
}

/// <summary>一个属性的 schema。</summary>
public sealed record BlockAttributeDefinition
{
    /// <summary>属性名：小写字母开头的驼峰或下划线名（JSON 键）。</summary>
    public required string Name { get; init; }

    /// <summary>类型。</summary>
    public required BlockAttributeType Type { get; init; }

    /// <summary>显示名（检查器里的标签）。</summary>
    public string? Title { get; init; }

    /// <summary>缺省值（JSON）；没有表示「缺省为空」。</summary>
    public JsonElement? Default { get; init; }

    /// <summary>必填。</summary>
    public bool Required { get; init; }

    /// <summary>枚举的取值。</summary>
    public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary>数值下限。</summary>
    public double? Min { get; init; }

    /// <summary>数值上限。</summary>
    public double? Max { get; init; }

    /// <summary>字符串最大长度。</summary>
    public int? MaxLength { get; init; }

    /// <summary>字符串须匹配的正则。</summary>
    public string? Pattern { get; init; }

    /// <summary>数组元素的类型。</summary>
    public BlockAttributeType? Items { get; init; }

    /// <summary>引用的目标：<c>content:{类型}</c>、<c>term:{分类法}</c>、<c>user</c>。</summary>
    public string? To { get; init; }

    /// <summary>纯文本的行内内容。类型为 <see cref="BlockAttributeType.RichText"/>，保留作者源码；渲染器负责安全转换或编码后输出。</summary>
    public bool Plain { get; init; }

    /// <summary>编辑器是否提供此属性的动态绑定入口；不影响已有绑定的服务端渲染。</summary>
    public bool Bindable { get; init; }

    /// <summary>原生属性角色；content 为作者内容，local 为编辑器局部值，未声明时为空。</summary>
    public string? Role { get; init; }

    /// <summary>字符串。</summary>
    public static BlockAttributeDefinition Text(string name, string? title = null, string? defaultValue = "", int? maxLength = null, string? pattern = null) =>
        new() { Name = name, Type = BlockAttributeType.Text, Title = title, Default = Json(defaultValue), MaxLength = maxLength, Pattern = pattern };

    /// <summary>整数。</summary>
    public static BlockAttributeDefinition WholeNumber(string name, string? title = null, int? defaultValue = null, int? min = null, int? max = null) =>
        new() { Name = name, Type = BlockAttributeType.WholeNumber, Title = title, Default = Json(defaultValue), Min = min, Max = max };

    /// <summary>数值。</summary>
    public static BlockAttributeDefinition Number(string name, string? title = null, double? defaultValue = null, double? min = null, double? max = null) =>
        new() { Name = name, Type = BlockAttributeType.Number, Title = title, Default = Json(defaultValue), Min = min, Max = max };

    /// <summary>布尔。</summary>
    public static BlockAttributeDefinition Boolean(string name, string? title = null, bool defaultValue = false) =>
        new() { Name = name, Type = BlockAttributeType.Boolean, Title = title, Default = Json(defaultValue) };

    /// <summary>枚举。</summary>
    public static BlockAttributeDefinition Enum(string name, IReadOnlyList<string> values, string? title = null, string? defaultValue = null) =>
        new() { Name = name, Type = BlockAttributeType.Enum, Title = title, Values = values, Default = Json(defaultValue ?? (values.Count > 0 ? values[0] : null)) };

    /// <summary>数组。</summary>
    public static BlockAttributeDefinition List(string name, BlockAttributeType items, string? title = null) =>
        new() { Name = name, Type = BlockAttributeType.List, Title = title, Items = items, Default = Json(Array.Empty<string>()) };

    /// <summary>对象。</summary>
    public static BlockAttributeDefinition Record(string name, string? title = null) =>
        new() { Name = name, Type = BlockAttributeType.Record, Title = title };

    /// <summary>行内富文本。</summary>
    public static BlockAttributeDefinition RichText(string name, string? title = null) =>
        new() { Name = name, Type = BlockAttributeType.RichText, Title = title, Default = Json("") };

    /// <summary>声明一个原样保存的纯文本内容属性，用于代码和 Markdown 等源码区块。</summary>
    public static BlockAttributeDefinition PlainText(string name, string? title = null) =>
        new() { Name = name, Type = BlockAttributeType.RichText, Title = title, Default = Json(""), Plain = true };

    /// <summary>媒体引用。</summary>
    public static BlockAttributeDefinition Media(string name, string? title = null) =>
        new() { Name = name, Type = BlockAttributeType.Media, Title = title };

    /// <summary>内容引用。</summary>
    public static BlockAttributeDefinition Ref(string name, string to, string? title = null) =>
        new() { Name = name, Type = BlockAttributeType.Ref, Title = title, To = to };

    /// <summary>颜色（调色板槽名）。</summary>
    public static BlockAttributeDefinition Color(string name, string? title = null, string? defaultValue = null) =>
        new() { Name = name, Type = BlockAttributeType.Color, Title = title, Default = Json(defaultValue) };

    /// <summary>地址。</summary>
    public static BlockAttributeDefinition Url(string name, string? title = null, string? defaultValue = "") =>
        new() { Name = name, Type = BlockAttributeType.Url, Title = title, Default = Json(defaultValue) };

    private static JsonElement? Json<T>(T? value) => value is null ? null : JsonSerializer.SerializeToElement(value, BlockRenderer.JsonOptions);
}

/// <summary>内容模型的种类。</summary>
public enum BlockContentKind
{
    /// <summary>原子：没有行内内容也没有子区块（图片、分隔线、插件的「配置 + 展示」区块）。</summary>
    None,

    /// <summary>文本区块：某个富文本属性就是行内内容（段落、标题、代码）。</summary>
    Inline,

    /// <summary>第一段文字是某个富文本属性，后面跟子区块（列表项、引用）。</summary>
    TextBlocks,

    /// <summary>容器：内容是子区块（多列、栏、分组、列表）。</summary>
    Blocks,
}

/// <summary>内容模型。</summary>
public sealed record BlockContent
{
    /// <summary>种类。</summary>
    public required BlockContentKind Kind { get; init; }

    /// <summary><see cref="BlockContentKind.Inline"/> / <see cref="BlockContentKind.TextBlocks"/> 时：作为内容的富文本属性名。</summary>
    public string? Attribute { get; init; }

    /// <summary>允许的子区块类型；空表示任意区块（<see cref="BlockContentKind.TextBlocks"/> 与 <see cref="BlockContentKind.Blocks"/> 用）。</summary>
    public IReadOnlyList<string> Allowed { get; init; } = [];

    /// <summary>原子。</summary>
    public static BlockContent None { get; } = new() { Kind = BlockContentKind.None };

    /// <summary>文本区块。</summary>
    /// <param name="attribute">作为内容的富文本属性名。</param>
    /// <returns>内容模型。</returns>
    public static BlockContent Inline(string attribute) => new() { Kind = BlockContentKind.Inline, Attribute = attribute };

    /// <summary>第一段 + 子区块。</summary>
    /// <param name="attribute">作为第一段的富文本属性名。</param>
    /// <param name="allowed">允许的子区块类型。</param>
    /// <returns>内容模型。</returns>
    public static BlockContent TextBlocks(string attribute, params IReadOnlyList<string> allowed) => new() { Kind = BlockContentKind.TextBlocks, Attribute = attribute, Allowed = allowed };

    /// <summary>容器。</summary>
    /// <param name="allowed">允许的子区块类型；空表示任意。</param>
    /// <returns>内容模型。</returns>
    public static BlockContent Blocks(params IReadOnlyList<string> allowed) => new() { Kind = BlockContentKind.Blocks, Allowed = allowed };
}

/// <summary>通用能力（相当于 WordPress 的 <c>supports</c>）：声明了的，核心自动生成编辑控件并在渲染时包上 class / style。</summary>
public sealed record BlockSupports
{
    /// <summary>整个区块承担内容角色，即使没有单独声明 content 属性也可在仅内容模式下编辑。</summary>
    public bool ContentRole { get; init; }
    /// <summary>原生交互能力声明；true 或含 clientNavigation=true 的对象允许查询局部导航。</summary>
    public JsonElement? Interactivity { get; init; }

    /// <summary>允许的对齐：<c>left</c> / <c>center</c> / <c>right</c> / <c>wide</c> / <c>full</c>；空表示不支持对齐。</summary>
    public IReadOnlyList<string> Align { get; init; } = [];

    /// <summary>背景色（取主题调色板）。</summary>
    public bool BackgroundColor { get; init; }

    /// <summary>文字色（取主题调色板）。</summary>
    public bool TextColor { get; init; }

    /// <summary>允许编辑内部元素颜色的目标：link、heading（含各级标题）、button；空表示不提供入口。</summary>
    public IReadOnlyList<string> ElementColors { get; init; } = [];

    /// <summary>允许作者选择主题阴影预设。</summary>
    public bool Shadow { get; init; }

    /// <summary>明确开放的边框控件：color、width、style、radius；空列表沿用显式边框属性的旧能力。</summary>
    public IReadOnlyList<string> BorderControls { get; init; } = [];

    /// <summary>按类别声明默认显示的作者控件；缺少类别沿用旧行为，显式空列表表示默认收起。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? DefaultControls { get; init; }

    /// <summary>允许选择背景渐变；旧显式渐变属性仍保持兼容。</summary>
    public bool Gradients { get; init; }

    /// <summary>字号预设与自定义字号。</summary>
    public bool FontSize { get; init; }

    /// <summary>主题字体预设。</summary>
    public bool FontFamily { get; init; }

    /// <summary>字重。</summary>
    public bool FontWeight { get; init; }

    /// <summary>正体与斜体。</summary>
    public bool FontStyle { get; init; }

    /// <summary>行高。</summary>
    public bool LineHeight { get; init; }

    /// <summary>字间距。</summary>
    public bool LetterSpacing { get; init; }

    /// <summary>文字装饰。</summary>
    public bool TextDecoration { get; init; }

    /// <summary>字母大小写。</summary>
    public bool TextTransform { get; init; }

    /// <summary>段落首行缩进。</summary>
    public bool TextIndent { get; init; }

    /// <summary>文本流的分栏数量，不改变区块布局。</summary>
    public bool TextColumns { get; init; }

    /// <summary>横排与竖排书写方向。</summary>
    public bool WritingMode { get; init; }

    /// <summary>按容器尺寸动态适应文字大小；不持久化测量字号。</summary>
    public bool FitText { get; init; }

    /// <summary>整体预设及四边独立的预设、自定义内边距。</summary>
    public bool Padding { get; init; }

    /// <summary>允许设置预设或自定义外边距的方向（<c>top</c> / <c>bottom</c> / <c>left</c> / <c>right</c>；空表示不支持）。</summary>
    public IReadOnlyList<string> Margin { get; init; } = [];

    /// <summary>自定义最小高度。</summary>
    public bool MinHeight { get; init; }

    /// <summary>自定义最小宽度。</summary>
    public bool MinWidth { get; init; }

    /// <summary>允许为根容器设置宽高比例。</summary>
    public bool AspectRatio { get; init; }

    /// <summary>容器的普通流与内容宽度布局；属性为 <c>layout</c>。</summary>
    public bool Layout { get; init; }

    /// <summary>布局面板是否开放内容对齐；缺省保留既有入口。</summary>
    public bool LayoutJustification { get; init; } = true;

    /// <summary>相邻子区块之间的间距，可独立于布局编辑启用。</summary>
    public bool BlockGap { get; init; }

    /// <summary>使用独立的纵向和横向区块间距。</summary>
    public bool BlockGapAxes { get; init; }

    /// <summary>锚点（<c>id</c>）。</summary>
    public bool Anchor { get; init; }

    /// <summary>自定义 class。</summary>
    public bool ClassName { get; init; } = true;

    /// <summary>是否出现在插入器与斜杠菜单里（相当于 WordPress supports 的 <c>inserter</c>）；<see langword="false"/> 的只能由别的入口插入（同步样板的引用区块）。</summary>
    public bool Inserter { get; init; } = true;

    /// <summary>同一篇文章是否可以插入多份。脚注等由整篇文章共享的区块只允许一份。</summary>
    public bool Multiple { get; init; } = true;

    /// <summary>是否允许编辑器显示锁定与解锁控件；锁定是编辑提示，不是服务端权限。</summary>
    public bool Lock { get; init; } = true;

    /// <summary>是否允许编辑器重命名区块；关闭控件仍保留已有名称。</summary>
    public bool Renaming { get; init; } = true;

    /// <summary>是否提供可见性控件与按设备隐藏；关闭后仍遵守已有的完全省略设置。</summary>
    public bool Visibility { get; init; } = true;

    /// <summary>容器是否支持「应用于所有内部区块」，通过 templateLock 限制内部结构的编辑。</summary>
    public bool TemplateLock { get; init; }

    /// <summary>不提供外观能力（自定义 class 与区块锁定仍可用）。</summary>
    public static BlockSupports None { get; } = new();
}

/// <summary>区块级缓存声明：输出按什么变化、带什么失效标签。</summary>
public sealed record BlockCache
{
    /// <summary>按什么变化：<c>attrs</c>、<c>context:{键}</c>、<c>user</c>；空表示只按属性。</summary>
    public IReadOnlyList<string> Vary { get; init; } = ["attrs"];

    /// <summary>失效标签模板，如 <c>content:{attrs.event}</c>。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>渲染方式的种类。</summary>
public enum BlockRenderKind
{
    /// <summary>不渲染（前台什么都不输出；编辑器里用预览占位）。</summary>
    None,

    /// <summary>Liquid 模板（与 <c>block.json</c> 同目录；主题可用 <c>blocks/{命名空间}/{名字}.liquid</c> 覆盖）。</summary>
    Liquid,

    /// <summary>C# 渲染器（<see cref="BlockRenderer{TAttrs}"/> 的子类，从 Shell 容器解析）。</summary>
    Renderer,
}

/// <summary>渲染方式。</summary>
public sealed record BlockRender
{
    /// <summary>种类。</summary>
    public required BlockRenderKind Kind { get; init; }

    /// <summary>Liquid 模板路径（相对定义所在目录，或主题 / 插件的模板名）。</summary>
    public string? Template { get; init; }

    /// <summary>C# 渲染器类型。</summary>
    public Type? RendererType { get; init; }

    /// <summary>不渲染。</summary>
    public static BlockRender None { get; } = new() { Kind = BlockRenderKind.None };

    /// <summary>Liquid 模板。</summary>
    /// <param name="template">模板路径。</param>
    /// <returns>渲染方式。</returns>
    public static BlockRender Liquid(string template) => new() { Kind = BlockRenderKind.Liquid, Template = template };

    /// <summary>C# 渲染器。</summary>
    /// <typeparam name="TRenderer">渲染器类型。</typeparam>
    /// <returns>渲染方式。</returns>
    public static BlockRender With<TRenderer>() where TRenderer : BlockRenderer => new() { Kind = BlockRenderKind.Renderer, RendererType = typeof(TRenderer) };
}

/// <summary>变体：预设的属性组合。</summary>
/// <param name="Name">变体名。</param>
/// <param name="Title">显示名。</param>
/// <param name="Attributes">预设属性（JSON 对象）。</param>
/// <param name="Icon">图标；空用区块的。</param>
/// <param name="Description">说明。</param>
public sealed record BlockVariation(string Name, string Title, JsonElement Attributes, string? Icon = null, string? Description = null)
{
    /// <summary>插入器仅展示变体列表，省略重复的区块自身入口。</summary>
    public bool IsDefault { get; init; }
}
