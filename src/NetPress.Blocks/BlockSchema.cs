using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>一条属性校验错误：给编辑器显示的中文句子。</summary>
/// <param name="Attribute">属性名；数组元素是 <c>名字[下标]</c>。</param>
/// <param name="Message">错误说明。</param>
public sealed record BlockAttributeError(string Attribute, string Message);

/// <summary>
/// 按区块定义处理属性：补缺省值、校验、版本迁移。不依赖容器，保存路径、渲染管线、预览接口都直接调用。
/// 不合法的属性只报错，不丢弃（编辑器把整块标成「需要检查」）；定义里没声明的键一律不动，插件升级期间的额外属性不会丢。
/// </summary>
public static partial class BlockSchema
{
    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    /// <summary>补缺省值：定义里有 <see cref="BlockAttributeDefinition.Default"/> 而属性里没有的键补上；已有的键与未声明的键都不动。</summary>
    /// <param name="definition">区块定义。</param>
    /// <param name="attrs">属性（可为 <see langword="null"/> 或非对象）。</param>
    /// <returns>补齐后的属性对象；不用补时原样返回。</returns>
    public static JsonElement ApplyDefaults(BlockDefinition definition, JsonElement? attrs)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var present = attrs is { ValueKind: JsonValueKind.Object } ? attrs.Value : (JsonElement?)null;
        var missing = false;
        foreach (var attribute in definition.Attributes)
        {
            if (attribute.Default is not null && (present is null || !present.Value.TryGetProperty(attribute.Name, out _)))
            {
                missing = true;
                break;
            }
        }

        if (!missing)
        {
            return present ?? EmptyObject;
        }

        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (present is { } existing)
        {
            foreach (var property in existing.EnumerateObject())
            {
                map[property.Name] = property.Value;
            }
        }

        foreach (var attribute in definition.Attributes)
        {
            if (attribute.Default is { } value && !map.ContainsKey(attribute.Name))
            {
                map[attribute.Name] = value;
            }
        }

        return JsonSerializer.SerializeToElement(map, BlockRenderer.JsonOptions);
    }

    /// <summary>按定义校验属性：类型、枚举取值、上下限、最大长度、正则、必填；数组按元素类型逐个校验。</summary>
    /// <param name="definition">区块定义。</param>
    /// <param name="attrs">属性（非对象视为「什么都没给」）。</param>
    /// <param name="translator">翻译器；不给时出源语言的原文。</param>
    /// <returns>错误列表；没有错误时为空。</returns>
    public static IReadOnlyList<BlockAttributeError> Validate(BlockDefinition definition, JsonElement attrs, ITranslator? translator = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        translator ??= I18n.Source;
        var errors = new List<BlockAttributeError>();
        var given = attrs.ValueKind == JsonValueKind.Object ? attrs : (JsonElement?)null;
        foreach (var attribute in definition.Attributes)
        {
            var has = given is { } element && element.TryGetProperty(attribute.Name, out var value) && value.ValueKind != JsonValueKind.Null
                ? value
                : (JsonElement?)null;
            if (has is not { } actual)
            {
                if (attribute.Required)
                {
                    errors.Add(new BlockAttributeError(attribute.Name, translator["{0}不能为空", Label(attribute)]));
                }

                continue;
            }

            Check(errors, attribute, attribute.Name, attribute.Type, actual, translator);
        }

        return errors;
    }

    /// <summary>
    /// 版本迁移：存储里的版本低于定义的版本时调用定义的 <see cref="BlockDefinition.Migrate"/>，没有迁移函数就只盖上新版本号。
    /// 版本已经够新时原样返回同一个实例。
    /// </summary>
    /// <param name="definition">区块定义。</param>
    /// <param name="block">区块。</param>
    /// <returns>迁移后的区块。</returns>
    public static Block Migrate(BlockDefinition definition, Block block)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(block);
        var from = block.Version ?? 1;
        if (from >= definition.Version)
        {
            return block;
        }

        var attrs = block.Attrs;
        if (definition.Migrate is { } migrate)
        {
            var source = (block.Attrs is { ValueKind: JsonValueKind.Object } element
                ? JsonNode.Parse(element.GetRawText()) as JsonObject
                : null) ?? new JsonObject();
            var upgraded = migrate(source, from) ?? source;
            using var document = JsonDocument.Parse(upgraded.ToJsonString());
            attrs = document.RootElement.Clone();
        }

        return new Block
        {
            Id = block.Id,
            Name = block.Name,
            Visibility = block.Visibility,
            Type = block.Type,
            Attrs = attrs,
            Version = definition.Version,
            Children = block.Children,
            Bindings = block.Bindings,
            IgnoredHookedBlocks = block.IgnoredHookedBlocks,
        };
    }

    private static void Check(List<BlockAttributeError> errors, BlockAttributeDefinition attribute, string path, BlockAttributeType type, JsonElement value, ITranslator translator)
    {
        switch (type)
        {
            case BlockAttributeType.Text:
            case BlockAttributeType.RichText:
                if (!Expect(errors, path, value, JsonValueKind.String, translator["{0}要是文字", Label(attribute)]))
                {
                    return;
                }

                CheckString(errors, attribute, path, value.GetString()!, translator);
                return;
            case BlockAttributeType.WholeNumber:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var whole))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是整数", Label(attribute)]));
                    return;
                }

                CheckRange(errors, attribute, path, whole, translator);
                return;
            case BlockAttributeType.Number:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是数值", Label(attribute)]));
                    return;
                }

                CheckRange(errors, attribute, path, number, translator);
                return;
            case BlockAttributeType.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是「是」或「否」", Label(attribute)]));
                }

                return;
            case BlockAttributeType.Enum:
                if (value.ValueKind != JsonValueKind.String || !attribute.Values.Contains(value.GetString()!, StringComparer.Ordinal))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}只能是 {1}", Label(attribute), string.Join(" / ", attribute.Values)]));
                }

                return;
            case BlockAttributeType.List:
                if (!Expect(errors, path, value, JsonValueKind.Array, translator["{0}要是一组值", Label(attribute)]))
                {
                    return;
                }

                if (attribute.Items is { } items)
                {
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Null)
                        {
                            Check(errors, attribute, $"{path}[{index}]", items, item, translator);
                        }

                        index++;
                    }
                }

                return;
            case BlockAttributeType.Record:
                Expect(errors, path, value, JsonValueKind.Object, translator["{0}要是一个对象", Label(attribute)]);
                return;
            case BlockAttributeType.Media:
                if (!IsPositiveId(value))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是媒体 ID", Label(attribute)]));
                }

                return;
            case BlockAttributeType.Ref:
                if (!IsPositiveId(value))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是内容 ID", Label(attribute)]));
                }

                return;
            case BlockAttributeType.Color:
                if (value.ValueKind != JsonValueKind.String || !ColorPattern().IsMatch(value.GetString()!))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是调色板里的颜色名", Label(attribute)]));
                }

                return;
            case BlockAttributeType.Url:
                if (value.ValueKind != JsonValueKind.String)
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是地址", Label(attribute)]));
                    return;
                }

                if (!IsAllowedUrl(value.GetString()!))
                {
                    errors.Add(new BlockAttributeError(path, translator["{0}要是 http(s) 地址，或以 / 开头的站内地址", Label(attribute)]));
                }

                return;
            default:
                return;
        }
    }

    private static void CheckString(List<BlockAttributeError> errors, BlockAttributeDefinition attribute, string path, string text, ITranslator translator)
    {
        if (attribute.MaxLength is { } maxLength && text.Length > maxLength)
        {
            errors.Add(new BlockAttributeError(path, translator["{0}最多 {1} 个字", Label(attribute), maxLength.ToString(CultureInfo.InvariantCulture)]));
        }

        if (attribute.Pattern is { Length: > 0 } pattern && !Regex.IsMatch(text, pattern, RegexOptions.None, PatternTimeout))
        {
            errors.Add(new BlockAttributeError(path, translator["{0}的格式不对", Label(attribute)]));
        }
    }

    private static void CheckRange(List<BlockAttributeError> errors, BlockAttributeDefinition attribute, string path, double value, ITranslator translator)
    {
        var tooSmall = attribute.Min is { } min && value < min;
        var tooLarge = attribute.Max is { } max && value > max;
        if (!tooSmall && !tooLarge)
        {
            return;
        }

        var message = (attribute.Min, attribute.Max) switch
        {
            ({ } low, { } high) => translator["{0}要在 {1} 到 {2} 之间", Label(attribute), Number(low), Number(high)],
            ({ } low, null) => translator["{0}不能小于 {1}", Label(attribute), Number(low)],
            (null, { } high) => translator["{0}不能大于 {1}", Label(attribute), Number(high)],
            _ => translator["{0}超出范围", Label(attribute)],
        };
        errors.Add(new BlockAttributeError(path, message));
    }

    private static bool Expect(List<BlockAttributeError> errors, string path, JsonElement value, JsonValueKind kind, string message)
    {
        if (value.ValueKind == kind)
        {
            return true;
        }

        errors.Add(new BlockAttributeError(path, message));
        return false;
    }

    private static bool IsPositiveId(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0;

    private static bool IsAllowedUrl(string url)
    {
        if (url.Length == 0)
        {
            return true;
        }

        if (url[0] == '/')
        {
            return !url.StartsWith("//", StringComparison.Ordinal);
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && (string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) || string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal));
    }

    private static string Label(BlockAttributeDefinition attribute) => attribute.Title is { Length: > 0 } title ? title : attribute.Name;

    private static string Number(double value) =>
        value == Math.Floor(value) && Math.Abs(value) < 1e15
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex ColorPattern();
}
