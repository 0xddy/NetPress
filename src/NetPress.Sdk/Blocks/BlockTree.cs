using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetPress.Blocks;

/// <summary>区块树里的一个区块：稳定 ID、类型、按区块 schema 校验的属性、子区块。</summary>
/// <remarks>反序列化 DTO，属性用 <c>set</c>（源生成器对 <c>init</c> 走参数化构造路径，缺省集合会变成 <see langword="null"/>）。</remarks>
public sealed class Block : IJsonOnDeserialized
{
    void IJsonOnDeserialized.OnDeserialized() => WordPressFieldBindings.Restore(this);

    /// <summary>稳定 ID，用于修订对比、协作、锚点；可为空。</summary>
    public string? Id { get; set; }

    /// <summary>编辑器中的自定义显示名称；不改变区块类型与正文，相当于 WordPress 的 <c>metadata.name</c>。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    /// <summary>区块可见性；<c>false</c> 从前台输出中省略，<c>{ "viewport": { "desktop": false, "tablet": false, "mobile": false } }</c> 按指定设备隐藏。相当于 WordPress 的 <c>metadata.blockVisibility</c>。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Visibility { get; set; }

    /// <summary>区块类型，如 <c>core/paragraph</c>。</summary>
    [JsonRequired]
    public string Type { get; set; } = "";

    /// <summary>属性；没有属性时为 <see langword="null"/>。</summary>
    public JsonElement? Attrs { get; set; }

    /// <summary>保存时发现属性不符合此区块的定义。保留属性和子区块以供编辑修正。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeedsReview { get; set; }

    /// <summary>属性结构的版本（JSON 里是 <c>v</c>）；没有表示 1。定义的版本更高时，读取按定义的 <see cref="BlockDefinition.Migrate"/> 升级。</summary>
    [JsonPropertyName("v")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Version { get; set; }

    /// <summary>子区块。</summary>
    public IReadOnlyList<Block> Children { get; set; } = [];

    /// <summary>属性绑定：属性名 → 数据源（见 <see cref="BlockBinding"/>）；渲染时按数据源的值替换属性。没有为 <see langword="null"/>。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BlockBinding>? Bindings { get; set; }

    /// <summary>
    /// 以这个区块为锚点时不再自动插的钩子区块（见 <see cref="BlockDefinition.BlockHooks"/>）：编辑器把钩子区块实体化进内容、
    /// 或用户在「插件」面板关掉它之后记在这里。相当于 WordPress 的 <c>metadata.ignoredHookedBlocks</c>。没有为 <see langword="null"/>。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? IgnoredHookedBlocks { get; set; }

    /// <summary>读一个字符串属性。</summary>
    /// <param name="name">属性名。</param>
    /// <returns>值；没有或不是字符串时为 <see langword="null"/>。</returns>
    public string? GetString(string name) =>
        Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>读一个整数属性。</summary>
    /// <param name="name">属性名。</param>
    /// <param name="fallback">缺省值。</param>
    /// <returns>值。</returns>
    public int GetInt32(string name, int fallback = 0) =>
        Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : fallback;

    /// <summary>读一个布尔属性。</summary>
    /// <param name="name">属性名。</param>
    /// <param name="fallback">缺省值。</param>
    /// <returns>值。</returns>
    public bool GetBoolean(string name, bool fallback = false) =>
        Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
}

/// <summary>
/// 内容正文的存储格式：JSON 区块树 <c>{ "v": 1, "blocks": [ … ] }</c>（见 18）。所有区块在服务端渲染；
/// 行内富文本是受限的 HTML 字符串。
/// </summary>
public sealed class BlockTree : IEquatable<BlockTree>
{
    /// <summary>当前格式版本。</summary>
    public const int CurrentVersion = 1;

    /// <summary>空正文。</summary>
    public static BlockTree Empty { get; } = new();

    /// <summary>格式版本。</summary>
    [JsonPropertyName("v")]
    public int Version { get; set; } = CurrentVersion;

    /// <summary>顶层区块。</summary>
    public IReadOnlyList<Block> Blocks { get; set; } = [];

    /// <summary>
    /// 整篇正文作为锚点（<see cref="BlockHookAnchors.PostContent"/>）时不再自动插的钩子区块；同 <see cref="Block.IgnoredHookedBlocks"/>，
    /// 相当于 WordPress 存在文章元数据 <c>_wp_ignored_hooked_blocks</c> 里的那份。没有为 <see langword="null"/>。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? IgnoredHookedBlocks { get; set; }

    /// <summary>是否没有任何区块。</summary>
    [JsonIgnore]
    public bool IsEmpty => Blocks.Count == 0;

    /// <summary>解析 JSON。</summary>
    /// <param name="json">区块树 JSON。</param>
    /// <returns>区块树；空白输入给空树。</returns>
    /// <exception cref="JsonException">不是合法的区块树。</exception>
    public static BlockTree Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        return JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.BlockTree) ?? Empty;
    }

    /// <summary>用一段或多段纯文本做正文：每个非空行一个 <c>core/paragraph</c>，文本会 HTML 编码。</summary>
    /// <param name="text">纯文本。</param>
    /// <returns>区块树。</returns>
    public static BlockTree FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var blocks = new List<Block>();
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            blocks.Add(Paragraph(System.Net.WebUtility.HtmlEncode(trimmed)));
        }

        return new BlockTree { Blocks = blocks };
    }

    /// <summary>一个段落区块。<paramref name="richText"/> 是受限的行内 HTML（<c>strong</c>、<c>em</c>、<c>a</c> 等），调用方负责清洗。</summary>
    /// <param name="richText">行内 HTML。</param>
    /// <returns>区块。</returns>
    public static Block Paragraph(string richText)
    {
        ArgumentNullException.ThrowIfNull(richText);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, string> { ["text"] = richText }, BlockTreeJsonContext.Default.DictionaryStringString));
        return new Block { Type = "core/paragraph", Attrs = document.RootElement.Clone() };
    }

    /// <summary>序列化成存储用的 JSON。</summary>
    /// <returns>JSON。</returns>
    public string ToJson() => JsonSerializer.Serialize(this, BlockTreeJsonContext.Default.BlockTree);

    /// <summary>按序列化后的 JSON 比较：两棵树内容相同即相等。</summary>
    /// <param name="other">另一棵树。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(BlockTree? other) => other is not null && (ReferenceEquals(this, other) || string.Equals(ToJson(), other.ToJson(), StringComparison.Ordinal));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as BlockTree);

    /// <inheritdoc />
    public override int GetHashCode() => ToJson().GetHashCode(StringComparison.Ordinal);

    /// <summary>深度优先遍历全部区块。</summary>
    /// <returns>区块序列。</returns>
    public IEnumerable<Block> Flatten()
    {
        var stack = new Stack<Block>();
        for (var i = Blocks.Count - 1; i >= 0; i--)
        {
            stack.Push(Blocks[i]);
        }

        while (stack.Count > 0)
        {
            var block = stack.Pop();
            yield return block;
            for (var i = block.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(block.Children[i]);
            }
        }
    }
}

/// <summary>区块树的 JSON 源生成上下文。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(BlockTree))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
public sealed partial class BlockTreeJsonContext : JsonSerializerContext;
