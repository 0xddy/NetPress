using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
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

    /// <summary>剔除与声明属性名仅大小写不同的非规范键（含表格/标签行内的 <c>cells</c>/<c>label</c>），避免大小写变体绕过清洗或覆盖规范属性。</summary>
    internal static JsonElement StripCaseVariantAttributes(BlockDefinition definition, JsonElement? attrs, out bool changed)
    {
        ArgumentNullException.ThrowIfNull(definition);
        changed = false;
        if (attrs is not { ValueKind: JsonValueKind.Object } element)
        {
            return attrs ?? EmptyObject;
        }

        if (!HasCaseVariantCollision(definition, element))
        {
            return element;
        }

        var mutable = JsonNode.Parse(element.GetRawText()) as JsonObject ?? [];
        foreach (var property in element.EnumerateObject())
        {
            if (IsCaseVariantOfDeclared(definition, property.Name))
            {
                changed |= mutable.Remove(property.Name);
            }
        }

        foreach (var attribute in definition.Attributes)
        {
            if (attribute is not { Type: BlockAttributeType.List, Items: BlockAttributeType.Record } || mutable[attribute.Name] is not JsonArray rows)
            {
                continue;
            }

            var hasLabels = definition.Name == "core/tab-list" && attribute.Name == "tabs";
            foreach (var row in rows)
            {
                if (row is not JsonObject obj)
                {
                    continue;
                }

                List<string>? toRemove = null;
                foreach (var entry in obj)
                {
                    if (IsNestedCaseVariant(entry.Key, hasLabels))
                    {
                        (toRemove ??= []).Add(entry.Key);
                    }
                }

                if (toRemove is not null)
                {
                    foreach (var key in toRemove)
                    {
                        changed |= obj.Remove(key);
                    }
                }
            }
        }

        return changed ? JsonNodes.ToElement(mutable) : element;
    }

    private static bool HasCaseVariantCollision(BlockDefinition definition, JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (IsCaseVariantOfDeclared(definition, property.Name))
            {
                return true;
            }
        }

        foreach (var attribute in definition.Attributes)
        {
            if (attribute is not { Type: BlockAttributeType.List, Items: BlockAttributeType.Record }
                || !element.TryGetProperty(attribute.Name, out var rows)
                || rows.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var hasLabels = definition.Name == "core/tab-list" && attribute.Name == "tabs";
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var entry in row.EnumerateObject())
                {
                    if (IsNestedCaseVariant(entry.Name, hasLabels))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsCaseVariantOfDeclared(BlockDefinition definition, string name)
    {
        foreach (var attribute in definition.Attributes)
        {
            if (string.Equals(name, attribute.Name, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, attribute.Name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (definition.Name is "core/html" or "core/freeform" && IsCaseVariant(name, "html"))
        {
            return true;
        }

        if (definition.Name == "core/footnotes" && IsCaseVariant(name, "notes"))
        {
            return true;
        }

        if (definition.Name == "core/list" && IsCaseVariant(name, "items"))
        {
            return true;
        }

        return IsCaseVariant(name, "customCss");
    }

    private static bool IsNestedCaseVariant(string name, bool hasLabels) =>
        IsCaseVariant(name, "cells") || (hasLabels && IsCaseVariant(name, "label"));

    private static bool IsCaseVariant(string actual, string canonical) =>
        string.Equals(actual, canonical, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(actual, canonical, StringComparison.Ordinal);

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
    public static IReadOnlyList<BlockAttributeError> Validate(BlockDefinition definition, JsonElement attrs, IStringLocalizer? translator = null)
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
                    errors.Add(new BlockAttributeError(attribute.Name, translator["BlockSchema.CannotBeEmpty", Label(attribute)].Value));
                }

                continue;
            }

            if (definition.Name is "core/navigation-link" or "core/navigation-submenu" or "core/button" && attribute.Name == "url" &&
                actual.ValueKind == JsonValueKind.String && NavigationUrl(actual.GetString(), allowRelativePath: definition.Name == "core/button") is not null)
            {
                continue;
            }
            if (definition.Name == "core/media-text" && attribute.Name == "href" && actual.ValueKind == JsonValueKind.String && NavigationUrl(actual.GetString()) is not null)
            {
                continue;
            }
            // WordPress 主题样板用 # 表示待替换的音频，播放器会保留该占位。
            if (definition.Name == "core/audio" && attribute.Name == "src" && actual.ValueKind == JsonValueKind.String && actual.GetString() == "#")
            {
                continue;
            }
            if (definition.Name == "core/image" && attribute.Name is "width" or "height")
            {
                if (ImageDimensions.Length(actual) is null)
                    errors.Add(new BlockAttributeError(attribute.Name, translator["BlockSchema.HasTheWrongFormat", Label(attribute)].Value));
                continue;
            }
            if (definition.Name == "core/image" && attribute.Name == "aspectRatio" && ImageDimensions.Ratio(actual.ValueKind == JsonValueKind.String ? actual.GetString() : null) is null)
            {
                errors.Add(new BlockAttributeError(attribute.Name, translator["BlockSchema.HasTheWrongFormat", Label(attribute)].Value));
                continue;
            }
            // WordPress 的原样板可能以字符串存储查询整数，渲染器也接受这一表示。
            if (definition.Name == "core/query" && attribute is { Type: BlockAttributeType.WholeNumber, Name: "perPage" or "offset" or "pages" } &&
                actual.ValueKind == JsonValueKind.String && int.TryParse(actual.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var queryInteger))
            {
                CheckRange(errors, attribute, attribute.Name, queryInteger, translator);
                continue;
            }
            Check(errors, attribute, attribute.Name, attribute.Type, actual, translator);
        }

        return errors;
    }

    /// <summary>按渲染时的版本和缺省值检查存储属性。诊断只标记区块，不改写持久化的值，也不在保存时读取绑定数据源。</summary>
    internal static bool NeedsReview(BlockDefinition? definition, Block block, JsonElement? storedAttrs)
    {
        if (definition is null || block.Version > definition.Version)
        {
            return block.NeedsReview;
        }

        if (storedAttrs is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null) })
        {
            return true;
        }

        try
        {
            if ((block.Version ?? 1) < definition.Version && definition.Migrate is not null)
            {
                storedAttrs = Migrate(definition, new Block { Type = block.Type, Version = block.Version, Attrs = storedAttrs }).Attrs;
            }

            var effective = ApplyDefaults(definition, storedAttrs);
            foreach (var error in Validate(definition, effective))
            {
                // 缺失的绑定属性要到前台才有值；显式填写的回退值仍按定义检查。
                if (block.Bindings?.ContainsKey(error.Attribute) != true ||
                    (effective.TryGetProperty(error.Attribute, out var fallback) && fallback.ValueKind != JsonValueKind.Null))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException or OverflowException or RegexMatchTimeoutException)
        {
            // 历史属性无法按新版定义迁移，或校验模式未能处理提交值，仍可保存并打开修正。
            return true;
        }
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
            attrs = JsonNodes.ToElement(upgraded);
        }

        return new Block
        {
            Id = block.Id,
            Name = block.Name,
            Visibility = block.Visibility,
            NeedsReview = block.NeedsReview,
            Type = block.Type,
            Attrs = attrs,
            Version = definition.Version,
            Children = block.Children,
            Bindings = block.Bindings,
            IgnoredHookedBlocks = block.IgnoredHookedBlocks,
        };
    }

    private static void Check(List<BlockAttributeError> errors, BlockAttributeDefinition attribute, string path, BlockAttributeType type, JsonElement value, IStringLocalizer translator)
    {
        switch (type)
        {
            case BlockAttributeType.Text:
            case BlockAttributeType.RichText:
                if (!Expect(errors, path, value, JsonValueKind.String, translator["BlockSchema.MustBeText", Label(attribute)].Value))
                {
                    return;
                }

                CheckString(errors, attribute, path, value.GetString()!, translator);
                return;
            case BlockAttributeType.WholeNumber:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var whole))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeAnInteger", Label(attribute)].Value));
                    return;
                }

                CheckRange(errors, attribute, path, whole, translator);
                return;
            case BlockAttributeType.Number:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeANumber", Label(attribute)].Value));
                    return;
                }

                CheckRange(errors, attribute, path, number, translator);
                return;
            case BlockAttributeType.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeYesOrNo", Label(attribute)].Value));
                }

                return;
            case BlockAttributeType.Enum:
                if (value.ValueKind != JsonValueKind.String || !attribute.Values.Contains(value.GetString()!, StringComparer.Ordinal))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBe", Label(attribute), string.Join(" / ", attribute.Values)].Value));
                }

                return;
            case BlockAttributeType.List:
                if (!Expect(errors, path, value, JsonValueKind.Array, translator["BlockSchema.MustBeAnArrayOfValues", Label(attribute)].Value))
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
                Expect(errors, path, value, JsonValueKind.Object, translator["BlockSchema.MustBeAnObject", Label(attribute)].Value);
                return;
            case BlockAttributeType.Media:
                if (!IsPositiveId(value))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeAMediaID", Label(attribute)].Value));
                }

                return;
            case BlockAttributeType.Ref:
                if (!IsPositiveId(value))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeAContentID", Label(attribute)].Value));
                }

                return;
            case BlockAttributeType.Color:
                if (value.ValueKind != JsonValueKind.String || !ColorPattern().IsMatch(value.GetString()!))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeAColorNameFromThePalette", Label(attribute)].Value));
                }

                return;
            case BlockAttributeType.Url:
                if (value.ValueKind != JsonValueKind.String)
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeAnAddress", Label(attribute)].Value));
                    return;
                }

                if (!IsAllowedUrl(value.GetString()!))
                {
                    errors.Add(new BlockAttributeError(path, translator["BlockSchema.MustBeAnHttpSAddressOrASiteAddress", Label(attribute)].Value));
                }

                return;
            default:
                return;
        }
    }

    private static void CheckString(List<BlockAttributeError> errors, BlockAttributeDefinition attribute, string path, string text, IStringLocalizer translator)
    {
        if (attribute.MaxLength is { } maxLength && text.Length > maxLength)
        {
            errors.Add(new BlockAttributeError(path, translator["BlockSchema.MayBeAtMostCharacters", Label(attribute), maxLength.ToString(CultureInfo.InvariantCulture)].Value));
        }

        if (attribute.Pattern is { Length: > 0 } pattern && !Regex.IsMatch(text, pattern, RegexOptions.None, PatternTimeout))
        {
            errors.Add(new BlockAttributeError(path, translator["BlockSchema.HasTheWrongFormat", Label(attribute)].Value));
        }
    }

    private static void CheckRange(List<BlockAttributeError> errors, BlockAttributeDefinition attribute, string path, double value, IStringLocalizer translator)
    {
        var tooSmall = attribute.Min is { } min && value < min;
        var tooLarge = attribute.Max is { } max && value > max;
        if (!tooSmall && !tooLarge)
        {
            return;
        }

        var message = (attribute.Min, attribute.Max) switch
        {
            ({ } low, { } high) => translator["BlockSchema.MustBeBetweenAnd", Label(attribute), Number(low), Number(high)].Value,
            ({ } low, null) => translator["BlockSchema.CannotBeLessThan", Label(attribute), Number(low)].Value,
            (null, { } high) => translator["BlockSchema.CannotBeGreaterThan", Label(attribute), Number(high)].Value,
            _ => translator["BlockSchema.IsOutOfRange", Label(attribute)].Value,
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

    /// <summary>渲染作者提供的链接时限制协议，防止旧正文或导入数据绕过保存时的校验。</summary>
    internal static string? NavigationUrl(string? value, bool allowRelativePath = true) =>
        NetPress.Kernel.Http.UrlSafety.TrySafeLink(value, allowRelative: allowRelativePath || IsRelativePrefix(value), allowMailtoTel: true);

    private static bool IsRelativePrefix(string? value) =>
        value?.TrimStart() is { Length: > 0 } trimmed && trimmed[0] is '/' or '#' or '?';

    /// <summary>在新窗口打开时去掉 opener，保留作者关系并补齐防护标记。</summary>
    internal static string BlankTargetRel(string? rel) => string.Join(' ', (rel ?? "")
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Where(static token => !token.Equals("opener", StringComparison.OrdinalIgnoreCase))
        .Append("noopener").Append("noreferrer").Distinct(StringComparer.OrdinalIgnoreCase));

    private static bool IsAllowedUrl(string url) =>
        url.Length == 0 || NetPress.Kernel.Http.UrlSafety.TrySafeLink(url, allowRelative: url[0] == '/', allowMailtoTel: false) is not null;

    private static string Label(BlockAttributeDefinition attribute) => attribute.Title is { Length: > 0 } title ? title : attribute.Name;

    private static string Number(double value) =>
        value == Math.Floor(value) && Math.Abs(value) < 1e15
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex ColorPattern();
}
