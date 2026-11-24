using System.Text.Json;

namespace NetPress.Blocks;

/// <summary><c>block.json</c> 读不进来：名字不合法、属性类型不认识、JSON 坏了。</summary>
public sealed class BlockManifestException : Exception
{
    /// <summary>创建异常。</summary>
    public BlockManifestException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public BlockManifestException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内层异常。</param>
    public BlockManifestException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="path">清单路径（有就带上，日志与后台诊断按它定位）。</param>
    /// <param name="innerException">内层异常。</param>
    public BlockManifestException(string message, string? path, Exception? innerException = null)
        : base(path is { Length: > 0 } ? $"{path}：{message}" : message, innerException)  // i18n: ignore
    {
        Path = path;
    }

    /// <summary>清单路径；不知道时为 <see langword="null"/>。</summary>
    public string? Path { get; }
}

/// <summary>
/// 把 <c>block.json</c> 读成 <see cref="BlockDefinition"/>。插件包里每个 <c>blocks/{名字}/block.json</c> 一个区块；
/// <c>"render": "render.liquid"</c> 解析成清单同目录下的模板路径。不认识的属性类型、不合法的名字一律报
/// <see cref="BlockManifestException"/>，由扫描方记日志并跳过。
/// </summary>
public static class BlockManifestReader
{
    /// <summary>清单文件名。</summary>
    public const string FileName = "block.json";

    /// <summary>区块目录名（相对插件目录）。</summary>
    public const string BlocksFolder = "blocks";

    private static readonly JsonElement EmptyAttributes = JsonDocument.Parse("{}").RootElement.Clone();
    private static readonly string[] DefaultSpacingControls = ["padding", "margin", "blockGap"];

    private static readonly Dictionary<string, BlockAttributeType> Types = new(StringComparer.Ordinal)
    {
        ["string"] = BlockAttributeType.Text,
        ["integer"] = BlockAttributeType.WholeNumber,
        ["number"] = BlockAttributeType.Number,
        ["boolean"] = BlockAttributeType.Boolean,
        ["enum"] = BlockAttributeType.Enum,
        ["array"] = BlockAttributeType.List,
        ["object"] = BlockAttributeType.Record,
        ["richtext"] = BlockAttributeType.RichText,
        ["media"] = BlockAttributeType.Media,
        ["ref"] = BlockAttributeType.Ref,
        ["color"] = BlockAttributeType.Color,
        ["url"] = BlockAttributeType.Url,
    };

    /// <summary>读一个清单文件。</summary>
    /// <param name="path">清单路径。</param>
    /// <returns>区块定义。</returns>
    /// <exception cref="BlockManifestException">清单不合法。</exception>
    public static BlockDefinition ReadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (IOException ex)
        {
            throw new BlockManifestException("读不到文件", path, ex);  // i18n: ignore
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new BlockManifestException("读不到文件", path, ex);  // i18n: ignore
        }

        return Read(json, System.IO.Path.GetDirectoryName(path), path);
    }

    /// <summary>读一份清单 JSON。</summary>
    /// <param name="json">清单内容。</param>
    /// <param name="directory">清单所在目录；给了才能把 <c>render</c> 解析成模板路径。</param>
    /// <returns>区块定义。</returns>
    /// <exception cref="BlockManifestException">清单不合法。</exception>
    public static BlockDefinition Read(string json, string? directory) => Read(json, directory, directory is { Length: > 0 } ? System.IO.Path.Combine(directory, FileName) : null);

    private static BlockDefinition Read(string json, string? directory, string? path)
    {
        ArgumentNullException.ThrowIfNull(json);
        BlockManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(json, BlockManifestJsonContext.Default.BlockManifest);
        }
        catch (JsonException ex)
        {
            throw new BlockManifestException($"不是合法的 JSON：{ex.Message}", path, ex);  // i18n: ignore
        }

        if (manifest is null)
        {
            throw new BlockManifestException("清单是空的", path);  // i18n: ignore
        }

        if (manifest.Name is not { Length: > 0 } name || !BlockRegistry.IsValidName(name))
        {
            throw new BlockManifestException($"区块名「{manifest.Name}」不合法：要写成「命名空间/名字」，小写字母开头，只能含小写字母、数字、连字符", path);  // i18n: ignore
        }

        if (manifest.Title is not { Length: > 0 } title)
        {
            throw new BlockManifestException($"区块「{name}」的清单没有 title", path);  // i18n: ignore
        }

        if (manifest.Version is { } version && version < 1)
        {
            throw new BlockManifestException($"区块「{name}」的 version 要 ≥ 1", path);  // i18n: ignore
        }

        var builder = new BlockDefinitionBuilder(name).Title(title).Description(manifest.Description);
        builder.Category(manifest.Category is { Length: > 0 } category ? category : BlockCategories.Widgets);
        if (manifest.Icon is { Length: > 0 } icon)
        {
            builder.Icon(icon);
        }

        if (manifest.Version is { } declared)
        {
            builder.Version(declared);
        }

        if (manifest.Keywords is { Count: > 0 } keywords)
        {
            builder.Keywords([.. keywords]);
        }

        if (manifest.Attributes is { Count: > 0 } attributes)
        {
            foreach (var (attributeName, schema) in attributes)
            {
                builder.Attribute(ReadAttribute(name, attributeName, schema, path));
            }
        }

        builder.Content(ReadContent(name, manifest.Content, path));
        if (manifest.Supports is { } supports)
        {
            builder.Supports(ReadSupports(supports));
            if (supports.Layout is { ValueKind: JsonValueKind.Object } layout && layout.TryGetProperty("default", out var defaultLayout) &&
                defaultLayout.ValueKind == JsonValueKind.Object && manifest.Attributes?.ContainsKey("layout") != true)
            {
                builder.Attribute(BlockAttributeDefinition.Record("layout") with { Default = defaultLayout.Clone() });
            }
        }

        if (manifest.Parent is { Count: > 0 } parents)
        {
            builder.Parent([.. parents]);
        }

        if (manifest.UsesContext is { Count: > 0 } uses)
        {
            builder.UsesContext([.. uses]);
        }

        if (manifest.Ancestor is { Count: > 0 } ancestors)
        {
            builder.Ancestor([.. ancestors]);
        }

        if (manifest.ProvidesContext is { Count: > 0 } provides)
        {
            builder.ProvidesContext([.. provides]);
        }

        if (manifest.BlockHooks is { Count: > 0 } hooks)
        {
            foreach (var (anchor, position) in hooks)
            {
                if (!BlockRegistry.IsValidName(anchor))
                {
                    throw new BlockManifestException($"区块「{name}」的 blockHooks 里的锚点「{anchor}」不是合法的区块名", path); // i18n: ignore — 开发者诊断。
                }

                if (anchor == name)
                {
                    throw new BlockManifestException($"区块「{name}」不能钩在自己上", path); // i18n: ignore — 开发者诊断。
                }

                builder.Hook(anchor, position switch
                {
                    "before" => BlockHookPosition.Before,
                    "after" => BlockHookPosition.After,
                    "firstChild" or "first_child" => BlockHookPosition.FirstChild,
                    "lastChild" or "last_child" => BlockHookPosition.LastChild,
                    _ => throw new BlockManifestException($"区块「{name}」钩在「{anchor}」上的位置「{position}」不认识：只能是 before / after / firstChild / lastChild", path), // i18n: ignore — 开发者诊断。
                });
            }
        }

        if (manifest.Cache is { } cache)
        {
            builder.Cache(new BlockCache
            {
                Vary = cache.Vary is { Count: > 0 } vary ? [.. vary] : ["attrs"],
                Tags = cache.Tags is { Count: > 0 } tags ? [.. tags] : [],
            });
        }

        if (manifest.Render is { Length: > 0 } template)
        {
            if (directory is { Length: > 0 })
            {
                var root = System.IO.Path.GetFullPath(directory);
                var combined = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, template));
                var prefix = root.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                if (System.IO.Path.IsPathRooted(template) || !combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BlockManifestException($"区块「{name}」的渲染模板路径「{template}」越出区块目录", path); // i18n: ignore — 开发者诊断。
                }

                builder.RenderLiquid(System.IO.Path.Combine(directory, template));
            }
            else
            {
                builder.RenderLiquid(template);
            }
        }

        if (manifest.Editor is { Length: > 0 } editor)
        {
            builder.Editor(editor, manifest.EditorStyle);
        }

        if (manifest.Style is { Length: > 0 } || manifest.ViewModule is { Length: > 0 })
        {
            builder.Assets(manifest.Style, manifest.ViewModule);
        }

        var definition = builder.Build();
        if (manifest.Variations is { Count: > 0 } variations)
        {
            var parsed = new List<BlockVariation>(variations.Count);
            foreach (var variation in variations)
            {
                if (variation.Name is not { Length: > 0 } variationName || variation.Title is not { Length: > 0 } variationTitle)
                {
                    throw new BlockManifestException($"区块「{name}」的变体缺少 name 或 title", path);  // i18n: ignore
                }

                parsed.Add(new BlockVariation(variationName, variationTitle, variation.Attributes ?? EmptyAttributes, variation.Icon, variation.Description));
            }

            definition = definition with { Variations = parsed };
        }

        return definition;
    }

    private static BlockAttributeDefinition ReadAttribute(string block, string name, BlockManifestAttributeSchema schema, string? path)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (!BlockRegistry.IsValidAttributeName(name))
        {
            throw new BlockManifestException($"区块「{block}」的属性名「{name}」不合法：小写字母开头，只能含字母、数字、下划线", path);  // i18n: ignore
        }

        var type = ReadType(block, name, schema.Type, path);
        BlockAttributeType? items = null;
        if (schema.Items is { Length: > 0 } itemType)
        {
            items = ReadType(block, name, itemType, path);
        }

        if (type == BlockAttributeType.Enum && schema.Values is not { Count: > 0 })
        {
            throw new BlockManifestException($"区块「{block}」的枚举属性「{name}」没有 values", path);  // i18n: ignore
        }

        return new BlockAttributeDefinition
        {
            Bindable = schema.Bindable,
            Name = name,
            Type = type,
            Title = schema.Title,
            Default = schema.Default,
            Required = schema.Required ?? false,
            Values = schema.Values is { Count: > 0 } values ? [.. values] : [],
            Min = schema.Min,
            Max = schema.Max,
            MaxLength = schema.MaxLength,
            Pattern = schema.Pattern,
            Items = items,
            To = schema.To,
        };
    }

    private static BlockAttributeType ReadType(string block, string name, string? type, string? path)
    {
        if (type is { Length: > 0 } declared && Types.TryGetValue(declared, out var parsed))
        {
            return parsed;
        }

        throw new BlockManifestException($"区块「{block}」的属性「{name}」的类型「{type}」不认识：只能是 {string.Join(" / ", Types.Keys)}", path);  // i18n: ignore
    }

    private static BlockContent ReadContent(string block, BlockManifestContent? content, string? path)
    {
        if (content?.Kind is not { Length: > 0 } kind || string.Equals(kind, "none", StringComparison.Ordinal))
        {
            return BlockContent.None;
        }

        IReadOnlyList<string> allowed = content.Allowed is { Count: > 0 } list ? [.. list] : [];
        switch (kind)
        {
            case "inline":
            case "textblocks":
                if (content.Attribute is not { Length: > 0 } attribute)
                {
                    throw new BlockManifestException($"区块「{block}」的 content.kind 是 {kind}，要同时给 content.attribute", path);  // i18n: ignore
                }

                return string.Equals(kind, "inline", StringComparison.Ordinal)
                    ? BlockContent.Inline(attribute)
                    : BlockContent.TextBlocks(attribute, allowed);
            case "blocks":
                return BlockContent.Blocks(allowed);
            default:
                throw new BlockManifestException($"区块「{block}」的 content.kind「{kind}」不认识：只能是 none / inline / textblocks / blocks", path);  // i18n: ignore
        }
    }

    private static Dictionary<string, IReadOnlyList<string>>? ReadDefaultControls(BlockManifestSupports supports)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (category, controls) in new[] { ("border", supports.Border?.DefaultControls), ("color", supports.Color?.DefaultControls), ("typography", supports.Typography?.DefaultControls), ("spacing", supports.Spacing?.DefaultControls) })
        {
            if (controls is not null)
            {
                // 原生间距面板逐项回落到 true，字典里没有声明的键不能当作 false。
                result[category] = category == "spacing"
                    ? DefaultSpacingControls.Where(key => !controls.TryGetValue(key, out var enabled) || enabled).ToArray()
                    : controls.Where(static item => item.Value).Select(static item => item.Key).ToArray();
            }
        }
        return result.Count > 0 ? result : null;
    }

    private static BlockSupports ReadSupports(BlockManifestSupports supports) => new()
    {
        Interactivity = supports.Interactivity,
        Align = supports.Align is { Count: > 0 } align ? [.. align] : [],
        BackgroundColor = supports.Color?.Background ?? false,
        TextColor = supports.Color?.Text ?? false,
        Gradients = supports.Color?.Gradients ?? false,
        DefaultControls = ReadDefaultControls(supports),
        Shadow = supports.Shadow?.ValueKind is JsonValueKind.True or JsonValueKind.Object,
        BorderControls = new[] { supports.Border?.Color == true ? "color" : null, supports.Border?.Width == true ? "width" : null, supports.Border?.Style == true ? "style" : null, supports.Border?.Radius == true ? "radius" : null }
            .OfType<string>().ToArray(),
        ElementColors = new[] { supports.Color?.Link == true ? "link" : null, supports.Color?.Heading == true ? "heading" : null, supports.Color?.Button == true ? "button" : null }
            .OfType<string>().ToArray(),
        FontSize = supports.Typography?.FontSize ?? false,
        FontFamily = supports.Typography?.FontFamily ?? supports.Typography?.NativeFontFamily ?? false,
        FontWeight = supports.Typography?.FontWeight ?? supports.Typography?.NativeFontWeight ?? false,
        FontStyle = supports.Typography?.FontStyle ?? supports.Typography?.NativeFontStyle ?? false,
        LineHeight = supports.Typography?.LineHeight ?? false,
        LetterSpacing = supports.Typography?.LetterSpacing ?? supports.Typography?.NativeLetterSpacing ?? false,
        TextDecoration = supports.Typography?.TextDecoration ?? supports.Typography?.NativeTextDecoration ?? false,
        TextTransform = supports.Typography?.TextTransform ?? supports.Typography?.NativeTextTransform ?? false,
        TextIndent = supports.Typography?.TextIndent ?? false,
        TextColumns = supports.Typography?.TextColumns ?? false,
        WritingMode = supports.Typography?.WritingMode ?? supports.Typography?.NativeWritingMode ?? false,
        FitText = supports.Typography?.FitText ?? false,
        Padding = supports.Spacing?.Padding ?? false,
        Margin = supports.Spacing?.Margin is { Count: > 0 } margin ? [.. margin] : [],
        MinHeight = supports.Dimensions?.MinHeight ?? false,
        MinWidth = supports.Dimensions?.MinWidth ?? false,
        AspectRatio = supports.Dimensions?.AspectRatio ?? false,
        Layout = supports.Layout is { ValueKind: JsonValueKind.True or JsonValueKind.Object },
        LayoutJustification = !(supports.Layout is { ValueKind: JsonValueKind.Object } layout && layout.TryGetProperty("allowJustification", out var allow) && allow.ValueKind == JsonValueKind.False),
        BlockGap = supports.Spacing?.BlockGap ?? false,
        BlockGapAxes = HasGapAxes(supports.Spacing?.BlockGapValue),
        Anchor = supports.Anchor ?? false,
        ClassName = supports.ClassName ?? true,
        Lock = supports.Lock ?? true,
        Renaming = supports.Renaming ?? true,
        Visibility = supports.Visibility ?? true,
        TemplateLock = supports.TemplateLock ?? false,
    };

    private static bool HasGapAxes(JsonElement? value)
    {
        if (value is not { } gap)
            return false;
        var sides = gap.ValueKind == JsonValueKind.Object && gap.TryGetProperty("sides", out var nested) ? nested : gap;
        return sides.ValueKind == JsonValueKind.Array &&
            sides.EnumerateArray().Any(static side => side.ValueKind == JsonValueKind.String && side.GetString() == "horizontal") &&
            sides.EnumerateArray().Any(static side => side.ValueKind == JsonValueKind.String && side.GetString() == "vertical");
    }
}
