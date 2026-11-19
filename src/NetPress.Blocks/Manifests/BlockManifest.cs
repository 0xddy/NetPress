using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetPress.Blocks;

/// <summary>
/// <c>block.json</c> 的反序列化 DTO（插件包里 <c>blocks/{名字}/block.json</c>，见 18 的区块定义示例）。
/// </summary>
/// <remarks>
/// 属性一律用 <c>set</c>：源生成器对 <c>init</c> 走参数化构造路径，缺省集合会变成 <see langword="null"/>。
/// <see cref="Attributes"/> 用 <see cref="Dictionary{TKey, TValue}"/>：反序列化按文档顺序逐个插入，字典在没有删除的情况下按插入顺序枚举，
/// 所以属性在定义里的顺序就是 JSON 里的顺序。
/// </remarks>
public sealed class BlockManifest
{
    /// <summary>JSON Schema 地址（只做文档用，读的时候忽略）。</summary>
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    /// <summary>区块名：<c>命名空间/名字</c>。</summary>
    public string? Name { get; set; }

    /// <summary>显示名。</summary>
    public string? Title { get; set; }

    /// <summary>一句话说明。</summary>
    public string? Description { get; set; }

    /// <summary>插入器里的分类。</summary>
    public string? Category { get; set; }

    /// <summary>图标名。</summary>
    public string? Icon { get; set; }

    /// <summary>属性结构版本。</summary>
    public int? Version { get; set; }

    /// <summary>搜索关键词。</summary>
    public List<string>? Keywords { get; set; }

    /// <summary>属性 schema，按 JSON 顺序。</summary>
    public Dictionary<string, BlockManifestAttributeSchema>? Attributes { get; set; }

    /// <summary>内容模型；没有表示原子区块。</summary>
    public BlockManifestContent? Content { get; set; }

    /// <summary>通用能力。</summary>
    public BlockManifestSupports? Supports { get; set; }

    /// <summary>只能出现在这些父区块里。</summary>
    public List<string>? Parent { get; set; }

    /// <summary>必须位于这些区块的后代中。</summary>
    public List<string>? Ancestor { get; set; }

    /// <summary>从父区块取的上下文键。</summary>
    public List<string>? UsesContext { get; set; }

    /// <summary>向子区块提供的上下文键。</summary>
    public List<string>? ProvidesContext { get; set; }

    /// <summary>区块钩子：锚点区块名 → 位置（<c>before</c> / <c>after</c> / <c>firstChild</c> / <c>lastChild</c>；也认 WordPress 的 <c>first_child</c> / <c>last_child</c>）。</summary>
    public Dictionary<string, string>? BlockHooks { get; set; }

    /// <summary>缓存声明。</summary>
    public BlockManifestCache? Cache { get; set; }

    /// <summary>Liquid 模板文件名（相对 <c>block.json</c> 所在目录）；没有表示不渲染。</summary>
    public string? Render { get; set; }

    /// <summary>编辑模块（相对插件 <c>wwwroot</c>）。</summary>
    public string? Editor { get; set; }

    /// <summary>编辑器里的样式表。</summary>
    public string? EditorStyle { get; set; }

    /// <summary>前台样式表。</summary>
    public string? Style { get; set; }

    /// <summary>前台交互模块。</summary>
    public string? ViewModule { get; set; }

    /// <summary>变体。</summary>
    public List<BlockManifestVariation>? Variations { get; set; }
}

/// <summary><c>block.json</c> 里一个属性的 schema。</summary>
public sealed class BlockManifestAttributeSchema
{
    /// <summary>编辑器可为此属性选择动态绑定。</summary>
    public bool Bindable { get; set; }

    /// <summary>类型：<c>string</c>、<c>integer</c>、<c>number</c>、<c>boolean</c>、<c>enum</c>、<c>array</c>、<c>object</c>、<c>richtext</c>、<c>media</c>、<c>ref</c>、<c>color</c>、<c>url</c>。</summary>
    public string? Type { get; set; }

    /// <summary>显示名。</summary>
    public string? Title { get; set; }

    /// <summary>缺省值。</summary>
    public JsonElement? Default { get; set; }

    /// <summary>必填。</summary>
    public bool? Required { get; set; }

    /// <summary>枚举的取值。</summary>
    public List<string>? Values { get; set; }

    /// <summary>数值下限。</summary>
    public double? Min { get; set; }

    /// <summary>数值上限。</summary>
    public double? Max { get; set; }

    /// <summary>字符串最大长度。</summary>
    public int? MaxLength { get; set; }

    /// <summary>字符串须匹配的正则。</summary>
    public string? Pattern { get; set; }

    /// <summary>数组元素的类型（取值同 <see cref="Type"/>）。</summary>
    public string? Items { get; set; }

    /// <summary>引用的目标，如 <c>content:event</c>。</summary>
    public string? To { get; set; }
}

/// <summary><c>block.json</c> 里的内容模型。</summary>
public sealed class BlockManifestContent
{
    /// <summary>种类：<c>none</c>、<c>inline</c>、<c>textblocks</c>、<c>blocks</c>。</summary>
    public string? Kind { get; set; }

    /// <summary>作为行内内容的富文本属性名。</summary>
    public string? Attribute { get; set; }

    /// <summary>允许的子区块类型。</summary>
    public List<string>? Allowed { get; set; }
}

/// <summary><c>block.json</c> 里的 <c>supports</c>。</summary>
public sealed class BlockManifestSupports
{
    /// <summary>原生交互能力，保留布尔或对象声明。</summary>
    public JsonElement? Interactivity { get; set; }

    /// <summary>允许的对齐。</summary>
    public List<string>? Align { get; set; }

    /// <summary>颜色。</summary>
    public BlockManifestColorSupport? Color { get; set; }

    /// <summary>排版。</summary>
    public BlockManifestTypographySupport? Typography { get; set; }

    /// <summary>间距。</summary>
    public BlockManifestSpacingSupport? Spacing { get; set; }

    /// <summary>尺寸。</summary>
    public BlockManifestDimensionsSupport? Dimensions { get; set; }

    /// <summary>容器布局；<c>true</c> 或配置对象表示启用。</summary>
    public JsonElement? Layout { get; set; }

    /// <summary>阴影；true 或配置对象表示启用。</summary>
    public JsonElement? Shadow { get; set; }

    /// <summary>明确开放的边框子控件，与 WordPress 清单命名一致。</summary>
    [JsonPropertyName("__experimentalBorder")]
    public BlockManifestBorderSupport? Border { get; set; }

    /// <summary>锚点。</summary>
    public bool? Anchor { get; set; }

    /// <summary>自定义 class。</summary>
    public bool? ClassName { get; set; }

    /// <summary>是否提供锁定与解锁控件。</summary>
    public bool? Lock { get; set; }

    /// <summary>是否提供区块重命名控件；缺省为 true。</summary>
    public bool? Renaming { get; set; }

    /// <summary>是否允许修改区块可见性；缺省允许。</summary>
    public bool? Visibility { get; set; }

    /// <summary>是否提供内部区块的模板锁定。</summary>
    public bool? TemplateLock { get; set; }
}

/// <summary>清单中明确开放的边框子控件。</summary>
public sealed class BlockManifestBorderSupport
{
    /// <summary>默认显示的作者控件。</summary>
    [JsonPropertyName("__experimentalDefaultControls")]
    public Dictionary<string, bool>? DefaultControls { get; set; }

    /// <summary>颜色。</summary>
    public bool? Color { get; set; }

    /// <summary>宽度。</summary>
    public bool? Width { get; set; }

    /// <summary>线型。</summary>
    public bool? Style { get; set; }

    /// <summary>圆角。</summary>
    public bool? Radius { get; set; }
}

/// <summary><c>supports.color</c>。</summary>
public sealed class BlockManifestColorSupport
{
    /// <summary>背景渐变。</summary>
    public bool? Gradients { get; set; }

    /// <summary>默认显示的作者控件。</summary>
    [JsonPropertyName("__experimentalDefaultControls")]
    public Dictionary<string, bool>? DefaultControls { get; set; }

    /// <summary>背景色。</summary>
    public bool? Background { get; set; }

    /// <summary>文字色。</summary>
    public bool? Text { get; set; }

    /// <summary>内部链接文字颜色。</summary>
    public bool? Link { get; set; }

    /// <summary>内部标题颜色。</summary>
    public bool? Heading { get; set; }

    /// <summary>内部按钮颜色。</summary>
    public bool? Button { get; set; }
}

/// <summary><c>supports.typography</c>。</summary>
public sealed class BlockManifestTypographySupport
{
    /// <summary>WordPress 清单中的排版能力别名。</summary>
    [JsonPropertyName("__experimentalFontFamily")]
    public bool? NativeFontFamily { get; set; }

    /// <summary>WordPress 清单中的排版能力别名。</summary>
    [JsonPropertyName("__experimentalFontWeight")]
    public bool? NativeFontWeight { get; set; }

    /// <summary>WordPress 清单中的排版能力别名。</summary>
    [JsonPropertyName("__experimentalFontStyle")]
    public bool? NativeFontStyle { get; set; }

    /// <summary>WordPress 清单中的排版能力别名。</summary>
    [JsonPropertyName("__experimentalTextTransform")]
    public bool? NativeTextTransform { get; set; }

    /// <summary>WordPress 清单中的排版能力别名。</summary>
    [JsonPropertyName("__experimentalTextDecoration")]
    public bool? NativeTextDecoration { get; set; }

    /// <summary>WordPress 清单中的排版能力别名。</summary>
    [JsonPropertyName("__experimentalLetterSpacing")]
    public bool? NativeLetterSpacing { get; set; }

    /// <summary>WordPress 清单中的横排与竖排能力别名。</summary>
    [JsonPropertyName("__experimentalWritingMode")]
    public bool? NativeWritingMode { get; set; }

    /// <summary>默认显示的作者控件。</summary>
    [JsonPropertyName("__experimentalDefaultControls")]
    public Dictionary<string, bool>? DefaultControls { get; set; }

    /// <summary>字号预设与自定义字号。</summary>
    public bool? FontSize { get; set; }

    /// <summary>主题字体预设。</summary>
    public bool? FontFamily { get; set; }

    /// <summary>字重。</summary>
    public bool? FontWeight { get; set; }

    /// <summary>正体与斜体。</summary>
    public bool? FontStyle { get; set; }

    /// <summary>行高。</summary>
    public bool? LineHeight { get; set; }

    /// <summary>字间距。</summary>
    public bool? LetterSpacing { get; set; }

    /// <summary>文字装饰。</summary>
    public bool? TextDecoration { get; set; }

    /// <summary>字母大小写。</summary>
    public bool? TextTransform { get; set; }

    /// <summary>段落首行缩进。</summary>
    public bool? TextIndent { get; set; }

    /// <summary>文本流分栏。</summary>
    public bool? TextColumns { get; set; }

    /// <summary>横排与竖排。</summary>
    public bool? WritingMode { get; set; }

    /// <summary>按容器适应文字大小。</summary>
    public bool? FitText { get; set; }
}

/// <summary><c>supports.spacing</c>。</summary>
public sealed class BlockManifestSpacingSupport
{
    /// <summary>默认显示的作者控件。</summary>
    [JsonPropertyName("__experimentalDefaultControls")]
    public Dictionary<string, bool>? DefaultControls { get; set; }

    /// <summary>布局容器的相邻子区块间距。</summary>
    [JsonIgnore]
    public bool? BlockGap
    {
        get => BlockGapValue?.ValueKind switch { JsonValueKind.True or JsonValueKind.Object or JsonValueKind.Array => true, JsonValueKind.False => false, _ => null };
        set => BlockGapValue = value.HasValue ? JsonSerializer.SerializeToElement(value.Value) : null;
    }

    /// <summary>原生清单的区块间距布尔值或双轴配置；保留旧布尔属性的源代码兼容性。</summary>
    [JsonPropertyName("blockGap")]
    public JsonElement? BlockGapValue { get; set; }

    /// <summary>内边距。</summary>
    public bool? Padding { get; set; }

    /// <summary>外边距的方向（<c>top</c> / <c>bottom</c> / <c>left</c> / <c>right</c>）。</summary>
    public List<string>? Margin { get; set; }
}

/// <summary><c>supports.dimensions</c>。</summary>
public sealed class BlockManifestDimensionsSupport
{
    /// <summary>宽高比例。</summary>
    public bool? AspectRatio { get; set; }

    /// <summary>最小高度。</summary>
    public bool? MinHeight { get; set; }

    /// <summary>最小宽度。</summary>
    public bool? MinWidth { get; set; }
}

/// <summary><c>block.json</c> 里的缓存声明。</summary>
public sealed class BlockManifestCache
{
    /// <summary>按什么变化。</summary>
    public List<string>? Vary { get; set; }

    /// <summary>失效标签模板。</summary>
    public List<string>? Tags { get; set; }
}

/// <summary><c>block.json</c> 里的一个变体。</summary>
public sealed class BlockManifestVariation
{
    /// <summary>变体名。</summary>
    public string? Name { get; set; }

    /// <summary>显示名。</summary>
    public string? Title { get; set; }

    /// <summary>预设属性。</summary>
    public JsonElement? Attributes { get; set; }

    /// <summary>图标。</summary>
    public string? Icon { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }
}

/// <summary><c>block.json</c> 的 JSON 源生成上下文。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(BlockManifest))]
public sealed partial class BlockManifestJsonContext : JsonSerializerContext;
