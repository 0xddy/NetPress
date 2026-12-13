using System.Text.Json;

namespace NetPress.Contents.Fields;

/// <summary>流式声明内容类型的字段（15 的 <c>.Fields(f =&gt; f.DateTime("starts_at", "开始时间", required: true, indexed: true))</c>）。</summary>
public sealed class FieldsBuilder
{
    private readonly List<FieldDefinition> _fields;
    private readonly Func<string, bool> _isValidName;
    private readonly string _nameRule;

    internal FieldsBuilder(List<FieldDefinition> fields)
        : this(fields, FieldNames.IsValid, "小写字母开头，只能含小写字母、数字、下划线，不超过 60 个字符")
    {
    }

    internal FieldsBuilder(List<FieldDefinition> fields, Func<string, bool> isValidName, string nameRule)
    {
        _fields = fields;
        _isValidName = isValidName;
        _nameRule = nameRule;
    }

    /// <summary>已声明的字段。</summary>
    public IReadOnlyList<FieldDefinition> Fields => _fields.AsReadOnly();

    /// <summary>加一个任意类型的字段。</summary>
    /// <param name="definition">定义。</param>
    /// <returns>构建器。</returns>
    /// <exception cref="ArgumentException">字段名不合法或重复。</exception>
    public FieldsBuilder Add(FieldDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!_isValidName(definition.Name))
        {
            throw new ArgumentException($"字段名「{definition.Name}」不合法：{_nameRule}", nameof(definition));
        }

        if (_fields.Any(f => f.Name == definition.Name))
        {
            throw new ArgumentException($"字段「{definition.Name}」已声明", nameof(definition));
        }

        _fields.Add(definition);
        return this;
    }

    /// <summary>加一个字段。</summary>
    /// <param name="type">字段类型名。</param>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <param name="settings">类型相关的设置（JSON 对象）。</param>
    /// <param name="defaultValue">默认值（JSON）。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Add(string type, string name, string label, bool required = false, bool indexed = false, JsonElement? settings = null, JsonElement? defaultValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return Add(new FieldDefinition { Name = name, Label = label, Type = type, Required = required, Indexed = indexed, Settings = settings, Default = defaultValue });
    }

    /// <summary>单行文本。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <param name="maxLength">最大长度。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Text(string name, string label, bool required = false, bool indexed = false, int? maxLength = null) =>
        Add(FieldTypes.Text, name, label, required, indexed, Settings(("maxLength", maxLength)));

    /// <summary>多行纯文本。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="maxLength">最大长度。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Textarea(string name, string label, bool required = false, int? maxLength = null) =>
        Add(FieldTypes.Textarea, name, label, required, indexed: false, Settings(("maxLength", maxLength)));

    /// <summary>行内富文本（受限 HTML，保存时清洗）。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder RichText(string name, string label, bool required = false) =>
        Add(FieldTypes.RichText, name, label, required);

    /// <summary>整数。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <param name="min">最小值。</param>
    /// <param name="max">最大值。</param>
    /// <returns>构建器。</returns>
    [SuppressMessage("Naming", "CA1720:标识符包含类型名称", Justification = "字段类型名就叫 integer")]
    public FieldsBuilder Integer(string name, string label, bool required = false, bool indexed = false, long? min = null, long? max = null) =>
        Add(FieldTypes.Integer, name, label, required, indexed, Settings(("min", min), ("max", max)));

    /// <summary>小数。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <param name="min">最小值。</param>
    /// <param name="max">最大值。</param>
    /// <returns>构建器。</returns>
    [SuppressMessage("Naming", "CA1720:标识符包含类型名称", Justification = "字段类型名就叫 decimal")]
    public FieldsBuilder Decimal(string name, string label, bool required = false, bool indexed = false, decimal? min = null, decimal? max = null) =>
        Add(FieldTypes.Decimal, name, label, required, indexed, Settings(("min", min), ("max", max)));

    /// <summary>布尔。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <param name="defaultValue">默认值。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Boolean(string name, string label, bool indexed = false, bool? defaultValue = null) =>
        Add(FieldTypes.Boolean, name, label, required: false, indexed, defaultValue: defaultValue is { } d ? JsonSerializer.SerializeToElement(d, FieldJsonContext.Default.Boolean) : null);

    /// <summary>日期时间。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder DateTime(string name, string label, bool required = false, bool indexed = false) =>
        Add(FieldTypes.DateTime, name, label, required, indexed);

    /// <summary>日期。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Date(string name, string label, bool required = false, bool indexed = false) =>
        Add(FieldTypes.Date, name, label, required, indexed);

    /// <summary>选项。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="options">可选值。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <param name="multiple">是否多选（值为字符串数组）。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Select(string name, string label, IReadOnlyList<string> options, bool required = false, bool indexed = false, bool multiple = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new SelectSettings { Options = [.. options], Multiple = multiple }, FieldJsonContext.Default.SelectSettings));
        return Add(FieldTypes.Select, name, label, required, indexed, document.RootElement.Clone());
    }

    /// <summary>媒体引用。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Media(string name, string label, bool required = false, bool indexed = false) =>
        Add(FieldTypes.Media, name, label, required, indexed);

    /// <summary>内容关联。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="targetType">关联的内容类型；<see langword="null"/> 不限。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <param name="multiple">是否多个。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Relation(string name, string label, string? targetType = null, bool required = false, bool indexed = false, bool multiple = false)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new RelationSettings { Target = targetType, Multiple = multiple }, FieldJsonContext.Default.RelationSettings));
        return Add(FieldTypes.Relation, name, label, required, indexed, document.RootElement.Clone());
    }

    /// <summary>邮箱。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <param name="indexed">是否可查询。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Email(string name, string label, bool required = false, bool indexed = false) =>
        Add(FieldTypes.Email, name, label, required, indexed);

    /// <summary>网址。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Url(string name, string label, bool required = false) =>
        Add(FieldTypes.Url, name, label, required);

    /// <summary>颜色。</summary>
    /// <param name="name">字段名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="required">是否必填。</param>
    /// <returns>构建器。</returns>
    public FieldsBuilder Color(string name, string label, bool required = false) =>
        Add(FieldTypes.Color, name, label, required);

    private static JsonElement? Settings(params IReadOnlyList<(string Name, object? Value)> values)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            if (value is not null)
            {
                map[name] = value;
            }
        }

        if (map.Count == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(map, FieldJsonContext.Default.DictionaryStringObject));
        return document.RootElement.Clone();
    }
}

/// <summary>选项字段的设置。</summary>
public sealed class SelectSettings
{
    /// <summary>可选值。</summary>
    public IReadOnlyList<string> Options { get; set; } = [];

    /// <summary>是否多选。</summary>
    public bool Multiple { get; set; }

    /// <summary>可选值的显示名（值 → 显示名）；没列的按值显示。</summary>
    public IDictionary<string, string>? Labels { get; set; }
}

/// <summary>关联字段的设置。</summary>
public sealed class RelationSettings
{
    /// <summary>关联的内容类型；<see langword="null"/> 不限。</summary>
    public string? Target { get; set; }

    /// <summary>是否多个。</summary>
    public bool Multiple { get; set; }
}

/// <summary>关联字段的一个值。</summary>
public sealed class ContentLink
{
    /// <summary>内容类型。</summary>
    public string Type { get; set; } = "";

    /// <summary>内容 ID。</summary>
    public long Id { get; set; }
}

/// <summary>字段设置与值的 JSON 源生成上下文。</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
[System.Text.Json.Serialization.JsonSerializable(typeof(SelectSettings))]
[System.Text.Json.Serialization.JsonSerializable(typeof(RelationSettings))]
[System.Text.Json.Serialization.JsonSerializable(typeof(ContentLink))]
[System.Text.Json.Serialization.JsonSerializable(typeof(ContentLink[]))]
[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, object>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(bool))]
[System.Text.Json.Serialization.JsonSerializable(typeof(int))]
[System.Text.Json.Serialization.JsonSerializable(typeof(long))]
[System.Text.Json.Serialization.JsonSerializable(typeof(double))]
[System.Text.Json.Serialization.JsonSerializable(typeof(decimal))]
[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
[System.Text.Json.Serialization.JsonSerializable(typeof(string[]))]
public sealed partial class FieldJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
