using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>文本区块的 WordPress 保存结构；只投影各区块已支持且通过校验的样式。</summary>
internal static partial class TextBlockTransfer
{
    private static readonly string[] Sides = ["top", "right", "bottom", "left"];

    internal static JsonObject Import(JsonObject? attrs, IElement? element, string text, bool heading, int level = 2, bool quote = false, bool expandUniformSpacing = false)
    {
        var result = new JsonObject { ["text"] = text };
        if (heading)
        {
            result["level"] = Math.Clamp(level, 1, 6);
            if (attrs?["levelOptions"] is JsonArray options)
            {
                result["levelOptions"] = new JsonArray(options.OfType<JsonValue>()
                    .Where(static value => value.TryGetValue<int>(out var number) && number is >= 1 and <= 6)
                    .Select(static value => value.DeepClone()).ToArray());
            }
        }
        var style = attrs?["style"] as JsonObject;
        if (BlockShadow.Stored(Text(attrs, "shadow") ?? Text(style, "shadow") ?? Css(element, "box-shadow")) is { } shadow)
            result["shadow"] = shadow;
        var tokens = ((Text(attrs, "className") ?? "") + " " + element?.ClassName).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var wpAlign = Text(attrs, "align");
        var width = Text(attrs, "blockWidth") ?? (wpAlign is "wide" or "full" ? wpAlign : null) ??
            tokens.FirstOrDefault(static token => token is "alignwide" or "alignfull")?[5..];
        if (width is "wide" or "full")
            result["blockWidth"] = width;
        var align = Text(style?["typography"] as JsonObject, "textAlign") ?? Text(attrs, "textAlign") ??
            (wpAlign is "left" or "center" or "right" ? wpAlign : null) ??
            tokens.FirstOrDefault(static token => token.StartsWith("has-text-align-", StringComparison.Ordinal))?[15..] ?? Css(element, "text-align");
        if (align is "left" or "center" or "right")
            result["align"] = align;
        if (!heading && (attrs?["dropCap"] is JsonValue drop && drop.TryGetValue<bool>(out var enabled) && enabled || tokens.Contains("has-drop-cap", StringComparer.Ordinal)))
            result["dropCap"] = true;
        Put("anchor", Text(attrs, "anchor") ?? element?.Id, Anchor());
        var variant = Text(attrs, "style") ?? tokens.FirstOrDefault(static token => token.StartsWith("is-style-", StringComparison.Ordinal))?[9..];
        Put("style", variant, Slug());
        var custom = tokens.Where(static token => ClassToken().IsMatch(token) && !Generated(token)).Distinct(StringComparer.Ordinal).ToArray();
        if (custom.Length > 0)
            result["className"] = string.Join(' ', custom);
        var css = Text(attrs, "customCss") ?? Text(style, "css");
        if (BlockCss.IsSupported(css))
            result["customCss"] = css;
        foreach (var (key, wp, property, suffix) in new[]
        {
            ("textColor", "text", "color", "-color"),
            ("backgroundColor", "background", "background-color", "-background-color"),
        })
        {
            var preset = Text(attrs, key) ?? tokens.FirstOrDefault(token => token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith(suffix, StringComparison.Ordinal) && token.Length > 4 + suffix.Length &&
                token is not ("has-text-color" or "has-background-color" or "has-border-color" or "has-link-color") &&
                (key != "textColor" || !token.EndsWith("-background-color", StringComparison.Ordinal) && !token.EndsWith("-border-color", StringComparison.Ordinal)))?[4..^suffix.Length];
            var value = Text(attrs, key == "textColor" ? "customTextColor" : "customBackgroundColor") ?? Text(style?["color"] as JsonObject, wp) ?? Css(element, property);
            preset ??= Preset(value, "color");
            Put(key, preset, Slug());
            Put(key == "textColor" ? "customTextColor" : "customBackgroundColor", value, Hex());
        }
        var gradient = Text(attrs, "gradient") ?? tokens.FirstOrDefault(static token => token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith("-gradient-background", StringComparison.Ordinal) && token.Length > 24)?[4..^20];
        var customGradient = Text(attrs, "customGradient") ?? Text(style?["color"] as JsonObject, "gradient") ?? Css(element, "background") ?? Css(element, "background-image");
        gradient ??= Preset(customGradient, "gradient");
        Put("gradient", gradient, Slug());
        if (BlockGradient.IsValid(customGradient))
            result["customGradient"] = customGradient;
        var size = Text(attrs, "customFontSize") ?? Text(style?["typography"] as JsonObject, "fontSize") ?? Css(element, "font-size");
        var sizePreset = Text(attrs, "fontSize") ?? Preset(size, "font-size") ?? tokens.FirstOrDefault(static token => token != "has-custom-font-size" && token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith("-font-size", StringComparison.Ordinal) && token.Length > 14)?[4..^10];
        Put("fontSize", sizePreset, Slug());
        Put("customFontSize", size, FontSize());
        var family = Text(attrs, "fontFamily") ?? Preset(Text(style?["typography"] as JsonObject, "fontFamily") ?? Css(element, "font-family"), "font-family") ??
            tokens.FirstOrDefault(static token => token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith("-font-family", StringComparison.Ordinal) && token.Length > 16)?[4..^12];
        Put("fontFamily", family, Slug());
        foreach (var (key, property, pattern) in TypographyRules)
            Put(key, Text(attrs, key) ?? Text(style?["typography"] as JsonObject, key) ?? Css(element, property), pattern);
        var columns = BlockTextFlow.ParseColumns(attrs?["textColumns"]?.ToString() ?? (style?["typography"] as JsonObject)?["textColumns"]?.ToString() ?? Css(element, "column-count"));
        if (columns is not null)
            result["textColumns"] = columns.Value;
        var fitText = attrs?["fitText"] is JsonValue fit && fit.TryGetValue<bool>(out var active) ? active : tokens.Contains("has-fit-text", StringComparer.Ordinal);
        if (fitText)
        {
            result["fitText"] = true;
            result.Remove("fontSize");
            result.Remove("customFontSize");
        }
        var spacing = style?["spacing"] as JsonObject;
        var padding = Text(attrs, "padding") ?? Preset(Text(spacing, "padding") ?? Css(element, "padding"), "spacing") ??
            tokens.FirstOrDefault(static token => token.StartsWith("has-padding-", StringComparison.Ordinal) && !Sides.Any(side => token.StartsWith("has-padding-" + side + "-", StringComparison.Ordinal)))?[12..];
        Put("padding", padding, Slug());
        foreach (var kind in new[] { "margin", "padding" })
        {
            var uniform = expandUniformSpacing && (kind == "margin" || padding is null) ? Text(spacing, kind) : null;
            foreach (var side in Sides)
            {
                var suffix = char.ToUpperInvariant(side[0]) + side[1..];
                var customKey = "custom" + char.ToUpperInvariant(kind[0]) + kind[1..] + suffix;
                var margin = Text(attrs, customKey) ?? Text(spacing?[kind] as JsonObject, side) ?? uniform ?? Css(element, kind + "-" + side);
                var prefix = "has-" + kind + "-" + side + "-";
                var preset = Text(attrs, kind + suffix) ?? Preset(margin, "spacing") ?? tokens.FirstOrDefault(token => token.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
                Put(kind + suffix, preset, Slug());
                Put(customKey, margin, kind == "margin" ? SignedLength() : Length());
            }
        }
        ImportBorders(result, attrs, style?["border"] as JsonObject, element, tokens);
        if (quote)
        {
            Put("minHeight", Text(attrs, "minHeight") ?? Text(style?["dimensions"] as JsonObject, "minHeight") ?? Css(element, "min-height"), Length());
            var blockGap = Text(style?["spacing"] as JsonObject, "blockGap");
            Put("blockGap", Text(attrs, "blockGap") ?? Preset(blockGap, "spacing"), Slug());
            Put("customBlockGap", Text(attrs, "customBlockGap") ?? blockGap, BlockGapLength());
        }
        return result;

        void Put(string key, string? value, Regex pattern)
        {
            if (value is not null && pattern.IsMatch(value))
                result[key] = value;
        }
    }

    /// <summary>按钮的外壳承载变体与自定义类，链接承载颜色、边框和排版。</summary>
    internal static JsonObject ImportButton(JsonObject? attrs, IElement? wrapper, IElement? link, string text)
    {
        var source = attrs?.DeepClone().AsObject() ?? new JsonObject();
        source["className"] = string.Join(' ', Text(source, "className"), wrapper?.ClassName);
        var result = Import(source, link, text, heading: false);
        // 锚点属于按钮外壳；注释属性优先于外壳 id，内层元素的 id 不升级为区块锚点。
        result.Remove("anchor");
        var anchor = Text(attrs, "anchor") ?? wrapper?.Id;
        if (anchor is not null && Anchor().IsMatch(anchor))
            result["anchor"] = anchor;
        var tag = Text(attrs, "tagName") ?? link?.LocalName;
        if (tag == "button")
            result["tagName"] = "button";
        // <a> 的 type 是 MIME 提示；休眠的按钮类型只从区块注释恢复。
        var type = Text(attrs, "type") ?? (tag == "button" ? link?.GetAttribute("type") : null);
        if (type is "submit" or "reset")
            result["type"] = type;
        if ((link?.GetAttribute("title") ?? Text(attrs, "title")) is { } title)
            result["title"] = title;
        var width = Text(attrs, "buttonWidth") ?? Text((attrs?["style"] as JsonObject)?["dimensions"] as JsonObject, "width");
        // WordPress 的旧数值宽比升级为百分数；仅成对的标准宽度标记可从纯 HTML 恢复。
        var tokens = (Text(source, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var legacyClass = tokens.FirstOrDefault(static token => token is "wp-block-button__width-25" or "wp-block-button__width-50" or "wp-block-button__width-75" or "wp-block-button__width-100");
        var legacyMarkers = legacyClass is not null && tokens.Contains("has-custom-width", StringComparer.Ordinal);
        if (width is null && attrs?["width"] is JsonValue oldWidth && oldWidth.TryGetValue<decimal>(out var percentage) && percentage > 0)
            width = percentage.ToString(CultureInfo.InvariantCulture) + "%";
        if (width is null && legacyMarkers)
            width = legacyClass![23..] + "%";
        if (BlockButtonWidth.IsValid(width))
        {
            result["buttonWidth"] = width;
            if (Text(result, "className") is { } custom)
            {
                var filtered = string.Join(' ', custom.Split(' ').Where(token => token is not ("has-custom-width" or "wp-block-button__width") && (!legacyMarkers || token != legacyClass)));
                if (filtered.Length == 0)
                    result.Remove("className");
                else
                    result["className"] = filtered;
            }
        }
        if (result["align"] is { } align)
            result["textAlign"] = align.DeepClone();
        foreach (var key in new[] { "align", "dropCap", "blockWidth", "marginTop", "marginRight", "marginBottom", "marginLeft", "customMarginTop", "customMarginRight", "customMarginBottom", "customMarginLeft" })
            result.Remove(key);
        return result;
    }

    /// <summary>代码复用文本外壳，但正文保留字面值，能力限制遵循代码区块契约。</summary>
    internal static JsonObject ImportCode(JsonObject? attrs, IElement? element, IElement? code, string text)
    {
        var result = Import(attrs, element, text, heading: false);
        foreach (var key in new[] { "align", "dropCap", "marginLeft", "marginRight", "customMarginLeft", "customMarginRight" })
            result.Remove(key);
        if (Text(result, "blockWidth") != "wide")
            result.Remove("blockWidth");
        var language = (Text(attrs, "language") ?? code?.ClassList.FirstOrDefault(static token => token.StartsWith("language-", StringComparison.Ordinal))?[9..])?.Trim();
        if (!string.IsNullOrEmpty(language) && language.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+' or '#' or '.'))
            result["language"] = language;
        return result;
    }

    /// <summary>列表复用文本样式外壳，保留显式起始值及切换无序后仍有效的编号设置。</summary>
    internal static JsonObject ImportList(JsonObject? attrs, IElement? element)
    {
        var result = Import(attrs, element, "", heading: false);
        foreach (var key in new[] { "text", "align", "dropCap", "blockWidth" })
            result.Remove(key);
        if (Text(result, "className") is { } custom)
        {
            var classes = custom.Split(' ').Where(static token => token is not ("alignleft" or "alignright" or "aligncenter"));
            var value = string.Join(' ', classes);
            if (value.Length == 0)
                result.Remove("className");
            else
                result["className"] = value;
        }
        var ordered = attrs?["ordered"] is JsonValue orderedValue && orderedValue.TryGetValue<bool>(out var flag) ? flag : element?.LocalName == "ol";
        if (ordered)
            result["ordered"] = true;
        var start = attrs?["start"]?.ToJsonString().Trim('"') ?? element?.GetAttribute("start");
        if (int.TryParse(start, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            result["start"] = number;
        var reversed = attrs?["reversed"] is JsonValue reversedValue && reversedValue.TryGetValue<bool>(out var reverse) ? reverse : element?.HasAttribute("reversed") == true;
        if (reversed)
            result["reversed"] = true;
        var type = Text(attrs, "type") ?? Css(element, "list-style-type") ?? (element?.GetAttribute("type") switch
        {
            "A" => "upper-alpha",
            "a" => "lower-alpha",
            "I" => "upper-roman",
            "i" => "lower-roman",
            "1" => "decimal",
            _ => null,
        });
        if (type is "decimal" or "upper-alpha" or "lower-alpha" or "upper-roman" or "lower-roman")
            result["type"] = type;
        return result;
    }

    /// <summary>分组复用通用样式校验，只投影当前容器支持的属性。</summary>
    internal static JsonObject ImportGroup(JsonObject? attrs, IElement? element, bool preserveTypography = true, bool expandUniformSpacing = false)
    {
        var result = Import(attrs, element, "", heading: false, quote: true, expandUniformSpacing: expandUniformSpacing);
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "anchor", "className", "style", "customCss", "blockWidth", "textColor", "customTextColor", "backgroundColor", "customBackgroundColor",
            "padding", "paddingTop", "paddingRight", "paddingBottom", "paddingLeft", "customPaddingTop", "customPaddingRight", "customPaddingBottom", "customPaddingLeft",
            "marginTop", "marginBottom", "customMarginTop", "customMarginBottom", "minHeight", "blockGap", "customBlockGap", "lineHeight", "elements",
            "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius", "shadow", "gradient", "customGradient", "aspectRatio",
        };
        if (preserveTypography)
        {
            foreach (var key in new[] { "fontSize", "customFontSize", "fontFamily", "fontWeight", "fontStyle", "letterSpacing", "textDecoration", "textTransform", "marginLeft", "marginRight", "customMarginLeft", "customMarginRight" })
                allowed.Add(key);
        }
        foreach (var key in result.Select(static pair => pair.Key).Where(key => !allowed.Contains(key)).ToArray())
            result.Remove(key);
        if (attrs?["metadata"] is JsonObject metadata)
            result["metadata"] = metadata.DeepClone();
        var ratio = Text(attrs, "aspectRatio") ?? Text((attrs?["style"] as JsonObject)?["dimensions"] as JsonObject, "aspectRatio") ?? Css(element, "aspect-ratio");
        if (ratio == "auto" || ImageTransfer.Ratio(ratio) is not null)
            result["aspectRatio"] = ratio;
        var sourcePair = attrs?["blockGap"] as JsonObject ?? ((attrs?["style"] as JsonObject)?["spacing"] as JsonObject)?["blockGap"] as JsonObject;
        if (sourcePair is not null)
        {
            var spacingPair = new JsonObject();
            foreach (var axis in new[] { "top", "left" })
            {
                var value = Text(sourcePair, axis);
                if (Preset(value, "spacing") is { } slug && Slug().IsMatch(slug))
                    spacingPair[axis] = "var:preset|spacing|" + slug;
                else if (value is not null && Length().IsMatch(value))
                    spacingPair[axis] = value;
            }
            if (spacingPair.Count > 0)
                result["blockGap"] = spacingPair;
        }
        if (result["blockWidth"] is { } width)
        {
            result["align"] = width.DeepClone();
            result.Remove("blockWidth");
        }
        if (Text(result, "className") is { } custom)
        {
            var classes = string.Join(' ', custom.Split(' ').Where(static token => token is not ("wp-block-group" or "np-group" or "np-block-group" or "has-link-color") &&
                !token.StartsWith("np-layout-", StringComparison.Ordinal) && !token.StartsWith("is-layout-", StringComparison.Ordinal) &&
                token is not ("is-position-sticky" or "is-position-fixed") && !token.StartsWith("wp-container-", StringComparison.Ordinal)));
            if (classes.Length == 0)
                result.Remove("className");
            else
                result["className"] = classes;
        }
        if ((attrs?["elements"] ?? (attrs?["style"] as JsonObject)?["elements"]) is { } elements &&
            BlockElements.Normalize(JsonSerializer.SerializeToElement(elements)) is { } normalizedElements)
        {
            result["elements"] = normalizedElements;
        }
        // 只接受已支持的定位类型；外来偏移和保存 HTML 的任意 CSS 不进入本站执行路径。
        var position = Text(attrs, "position") ?? Text((attrs?["style"] as JsonObject)?["position"] as JsonObject, "type");
        if (position == "sticky")
            result["position"] = position;
        var tag = Text(attrs, "tagName") ?? element?.LocalName;
        if (tag is "header" or "main" or "section" or "article" or "aside" or "footer" or "nav")
            result["tagName"] = tag;
        var label = Text(attrs, "ariaLabel") ?? element?.GetAttribute("aria-label");
        if (tag == "nav" && label is { Length: <= 256 } && !string.IsNullOrWhiteSpace(label))
            result["ariaLabel"] = label;
        var minWidth = Text(attrs, "minWidth") ?? Text((attrs?["style"] as JsonObject)?["dimensions"] as JsonObject, "minWidth") ?? Css(element, "min-width");
        if (minWidth is not null && BlockGapLength().IsMatch(minWidth))
            result["minWidth"] = minWidth;
        if (attrs?["layout"] is JsonObject layout &&
            (layout["type"] is null || layout["type"] is JsonValue modeValue && modeValue.TryGetValue<string>(out var layoutMode) && layoutMode is "default" or "constrained" or "flex" or "grid"))
        {
            var saved = new JsonObject();
            if (Text(layout, "type") is { } mode)
                saved["type"] = mode;
            if (Text(layout, "type") == "flex")
            {
                // 原生保存结构只保留显式设置；方向、换行与对齐不从任意 HTML/CSS 推断。
                if (Text(layout, "orientation") is ("horizontal" or "vertical") and var orientation)
                    saved["orientation"] = orientation;
                if (Text(layout, "flexWrap") is ("wrap" or "nowrap") and var wrap)
                    saved["flexWrap"] = wrap;
                if (Text(layout, "justifyContent") is ("left" or "center" or "right" or "space-between" or "stretch") and var justify)
                    saved["justifyContent"] = justify;
                if (Text(layout, "verticalAlignment") is ("top" or "center" or "bottom" or "stretch" or "space-between") and var vertical)
                    saved["verticalAlignment"] = vertical;
            }
            else if (Text(layout, "type") == "grid")
            {
                foreach (var key in new[] { "columnCount", "rowCount" })
                {
                    if (layout[key] is JsonValue count && count.TryGetValue<int>(out var number) && number > 0)
                        saved[key] = number;
                }
                if (Text(layout, "minimumColumnWidth") is { } minimum && BlockGapLength().IsMatch(minimum))
                    saved["minimumColumnWidth"] = minimum;
                foreach (var key in new[] { "autoFit", "isManualPlacement" })
                {
                    if (layout[key] is JsonValue boolean && boolean.TryGetValue<bool>(out var enabled))
                        saved[key] = enabled;
                }
            }
            else
            {
                foreach (var key in new[] { "contentSize", "wideSize" })
                {
                    if (Text(layout, key) is { } size && BlockGapLength().IsMatch(size))
                        saved[key] = size;
                }
                if (Text(layout, "justifyContent") is ("left" or "center" or "right") and var justify)
                    saved["justifyContent"] = justify;
            }
            result["layout"] = saved;
        }
        if (Text(attrs, "templateLock") is ("all" or "insert" or "contentOnly") and var locked)
            result["templateLock"] = locked;
        else if (attrs?["templateLock"] is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag)
            result["templateLock"] = false;
        return result;
    }

    /// <summary>图片外层只承接已经通过通用样式校验的四边外距，不混入 img 的效果。</summary>
    internal static string MarginDeclarations(JsonObject? attrs)
    {
        var normalized = Import(attrs, null, "", heading: false, quote: true);
        var declarations = new List<string>();
        foreach (var side in Sides)
        {
            var suffix = char.ToUpperInvariant(side[0]) + side[1..];
            if (Text(normalized, "margin" + suffix) is { } preset)
                declarations.Add("margin-" + side + ":var(--wp--preset--spacing--" + preset + ")");
            else if (Text(normalized, "customMargin" + suffix) is { } margin)
                declarations.Add("margin-" + side + ":" + margin);
        }
        return string.Join(';', declarations);
    }

    /// <summary>动态区块复用外观投影时，显式保留其自身的合法样式名，不受投影原型的样式白名单限制。</summary>
    internal static void PreserveStyle(Block block, JsonObject attrs)
    {
        if (block.GetString("style") is not { Length: > 0 } style || !style.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            return;
        var classes = (Text(attrs, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var token = "is-style-" + style;
        if (!classes.Contains(token, StringComparer.Ordinal))
            classes.Add(token);
        attrs["className"] = string.Join(' ', classes);
    }

    internal static (string? Attributes, string Html) Export(Block block, string? renderedCode = null, string? listItems = null, string? quoteContent = null, IElement? buttonLink = null, string? groupContent = null, bool preserveGroupTypography = true, bool includeAspectRatio = false)
    {
        var heading = block.Type == "core/heading";
        var code = block.Type == "core/code";
        var list = block.Type == "core/list";
        var pullquote = block.Type == "core/pullquote";
        var quote = pullquote || block.Type == "core/quote";
        var button = block.Type == "core/button";
        var group = block.Type == "core/group";
        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText()) as JsonObject : null;
        var normalized = group ? ImportGroup(attrs, null, preserveGroupTypography) : button ? ImportButton(attrs, null, null, block.GetString("text") ?? "") : quote ? QuoteTransfer.Import(attrs, null, pullquote: pullquote) : list ? ImportList(attrs, null) : code ? ImportCode(attrs, null, null, block.GetString("text") ?? "") :
            Import(attrs, null, block.GetString("text") ?? "", heading, block.GetInt32("level", 2));
        var wp = new JsonObject();
        if ((pullquote || group) && attrs?["metadata"] is JsonObject metadata)
            wp["metadata"] = metadata.DeepClone();
        if (button)
        {
            if (Text(normalized, "tagName") == "button")
                wp["tagName"] = "button";
            if (Text(normalized, "type") is { } buttonType)
                wp["type"] = buttonType;
        }
        var classes = new List<string>();
        var declarations = new List<string>();
        var style = new JsonObject();
        if (BlockShadow.Stored(Text(normalized, "shadow")) is { } shadow)
        {
            style["shadow"] = shadow;
            declarations.Add("box-shadow:" + BlockShadow.Css(shadow)!.Replace("--np-shadow-", "--wp--preset--shadow--", StringComparison.Ordinal));
        }
        var colors = new JsonObject();
        var typography = new JsonObject();
        if (group)
        {
            classes.Add("wp-block-group");
            // WordPress 在服务端注入定位类和样式；save 结构只保留标准注释属性。
            if (Text(normalized, "position") == "sticky")
                style["position"] = new JsonObject { ["type"] = "sticky", ["top"] = "0px" };
            foreach (var key in new[] { "tagName", "layout", "templateLock", "ariaLabel" })
            {
                if (normalized[key] is { } value)
                    wp[key] = value.DeepClone();
            }
        }
        if (code)
            classes.Add("wp-block-code");
        if (quote)
            classes.Add(pullquote ? "wp-block-pullquote" : "wp-block-quote");
        if (quote || group)
        {
            if (normalized["elements"] is { } elements)
            {
                style["elements"] = elements.DeepClone();
                // WordPress 仅为默认链接文字色生成标记，悬停色与标题元素不生成根节点颜色类。
                if (BlockElements.TextColor(JsonSerializer.SerializeToElement(elements), "link") is not null)
                    classes.Add("has-link-color");
            }
        }
        if (quote)
        {
            var background = new JsonObject();
            foreach (var (key, _) in QuoteTransfer.BackgroundFields)
            {
                if (normalized[key] is { } value)
                    background[key] = value.DeepClone();
            }
            if (background.Count > 0)
                style["background"] = background;
            if (normalized["allowedBlocks"] is { } allowed)
                wp["allowedBlocks"] = allowed.DeepClone();
            if (Text(normalized, "textAlign") is { } textAlign)
            {
                wp["textAlign"] = textAlign;
                classes.Add("has-text-align-" + textAlign);
            }
        }
        if (list)
        {
            classes.Add("wp-block-list");
            foreach (var key in new[] { "ordered", "type", "start", "reversed" })
            {
                if (normalized[key] is { } value)
                    wp[key] = value.DeepClone();
            }
            if (normalized["ordered"] is not null && Text(normalized, "type") is { } type && type != "decimal")
                declarations.Add("list-style-type:" + type);
        }
        if (heading)
        {
            classes.Add("wp-block-heading");
            if (normalized["level"]!.GetValue<int>() != 2)
                wp["level"] = normalized["level"]!.DeepClone();
            if (normalized["levelOptions"] is { } options)
                wp["levelOptions"] = options.DeepClone();
        }
        if (Text(normalized, button ? "textAlign" : "align") is { } align)
        {
            if (quote || group)
            {
                wp["align"] = align;
                classes.Add("align" + align);
            }
            else
            {
                if (button)
                    wp["textAlign"] = align;
                else
                    typography["textAlign"] = align;
                classes.Add("has-text-align-" + align);
            }
        }
        if (normalized["fitText"]?.GetValue<bool>() == true)
        {
            wp["fitText"] = true;
            classes.Add("has-fit-text");
        }
        if (normalized["dropCap"] is not null)
        {
            wp["dropCap"] = true;
            classes.Add("has-drop-cap");
        }
        if (Text(normalized, "blockWidth") is { } width)
        {
            wp["align"] = width;
            classes.Add("align" + width);
        }
        var custom = Text(normalized, "className");
        if (Text(normalized, "style") is { } variant)
            custom = custom is null ? "is-style-" + variant : custom + " is-style-" + variant;
        if (custom is not null)
        {
            wp["className"] = custom;
            classes.Add(custom);
        }
        if (button && Text(normalized, "anchor") is { } buttonAnchor)
            wp["anchor"] = buttonAnchor;
        var border = ExportBorders(normalized, wp, classes, declarations);
        if (border.Count > 0)
            style["border"] = border;
        // WordPress 将自定义 CSS 标记放在颜色能力生成的类之前，声明仅写在注释的 style.css。
        if (Text(normalized, "customCss") is { } css)
        {
            style["css"] = css;
            classes.Add("has-custom-css");
        }
        var textPreset = Text(normalized, "textColor");
        var backgroundPreset = Text(normalized, "backgroundColor");
        var gradient = Text(normalized, "gradient");
        var customGradient = Text(normalized, "customGradient");
        if (gradient is not null)
        {
            wp["gradient"] = gradient;
            classes.Add("has-" + gradient + "-gradient-background");
        }
        if (textPreset is not null)
        {
            wp["textColor"] = textPreset;
            classes.Add("has-" + textPreset + "-color");
        }
        if (backgroundPreset is not null)
        {
            wp["backgroundColor"] = backgroundPreset;
            // 自定义渐变覆盖预设纯色时，WordPress 只在注释中保留被遮住的纯色预设。
            if (gradient is not null || customGradient is null)
                classes.Add("has-" + backgroundPreset + "-background-color");
        }
        if (textPreset is not null || Text(normalized, "customTextColor") is not null)
            classes.Add("has-text-color");
        if (backgroundPreset is not null || Text(normalized, "customBackgroundColor") is not null || gradient is not null || customGradient is not null)
            classes.Add("has-background");
        AddColor("customTextColor", "text", "color");
        if (customGradient is not null)
        {
            colors["gradient"] = customGradient;
            if (gradient is null)
                declarations.Add("background:" + customGradient);
        }
        AddColor("customBackgroundColor", "background", "background-color");
        var spacing = new JsonObject();
        foreach (var kind in new[] { "margin", "padding" })
        {
            var margins = new JsonObject();
            var allPadding = kind == "padding" ? Text(normalized, "padding") : null;
            if (allPadding is not null && !Sides.Any(side => Text(normalized, "padding" + char.ToUpperInvariant(side[0]) + side[1..]) is not null || Text(normalized, "customPadding" + char.ToUpperInvariant(side[0]) + side[1..]) is not null))
            {
                spacing["padding"] = "var:preset|spacing|" + allPadding;
                declarations.Add("padding:var(--wp--preset--spacing--" + allPadding + ")");
                continue;
            }
            foreach (var side in Sides)
            {
                var suffix = char.ToUpperInvariant(side[0]) + side[1..];
                if (Text(normalized, kind + suffix) is { } preset)
                {
                    margins[side] = "var:preset|spacing|" + preset;
                    declarations.Add(kind + "-" + side + ":var(--wp--preset--spacing--" + preset + ")");
                }
                else if (Text(normalized, "custom" + char.ToUpperInvariant(kind[0]) + kind[1..] + suffix) is { } margin)
                {
                    margins[side] = margin;
                    declarations.Add(kind + "-" + side + ":" + margin);
                }
                else if (kind == "padding" && Text(normalized, "padding") is { } all)
                {
                    margins[side] = "var:preset|spacing|" + all;
                    declarations.Add("padding-" + side + ":var(--wp--preset--spacing--" + all + ")");
                }
            }
            if (margins.Count > 0)
                spacing[kind] = margins;
        }
        if (quote || group)
        {
            // WordPress 只在注释属性中保存容器的子块间距，不把本站运行时变量写进保存 HTML。
            if (normalized["blockGap"] is JsonObject pair)
                spacing["blockGap"] = pair.DeepClone();
            else if (Text(normalized, "blockGap") is { } gapPreset)
                spacing["blockGap"] = "var:preset|spacing|" + gapPreset;
            else if (Text(normalized, "customBlockGap") is { } blockGap)
                spacing["blockGap"] = blockGap;
        }
        if (spacing.Count > 0)
            style["spacing"] = spacing;
        if ((quote || group) && Text(normalized, "minHeight") is { } minHeight)
        {
            style["dimensions"] = new JsonObject { ["minHeight"] = minHeight };
            declarations.Add("min-height:" + minHeight);
        }
        if (group && Text(normalized, "minWidth") is { } minWidth)
        {
            var dimensions = style["dimensions"] as JsonObject ?? new JsonObject();
            dimensions["minWidth"] = minWidth;
            if (style["dimensions"] is null)
                style["dimensions"] = dimensions;
            declarations.Add("min-width:" + minWidth);
        }
        if (includeAspectRatio)
        {
            var ratio = Text(normalized, "aspectRatio");
            if (ratio == "auto" || ImageTransfer.Ratio(ratio) is not null)
            {
                var dimensions = style["dimensions"] as JsonObject ?? new JsonObject();
                dimensions["aspectRatio"] = ratio;
                if (style["dimensions"] is null)
                    style["dimensions"] = dimensions;
                declarations.Add("aspect-ratio:" + ratio);
                if (ratio != "auto")
                {
                    classes.Add("has-aspect-ratio");
                    declarations.RemoveAll(static declaration => declaration.StartsWith("min-height:", StringComparison.Ordinal));
                    declarations.Add("min-height:unset");
                    declarations.Add("height:unset");
                }
            }
            if ((ratio is null or "auto") && Text(normalized, "minHeight") is not null)
                declarations.Add("aspect-ratio:unset");
        }
        if (Text(normalized, "fontFamily") is { } fontFamily)
        {
            wp["fontFamily"] = fontFamily;
            classes.Add("has-" + fontFamily + "-font-family");
        }
        if (Text(normalized, "fontSize") is { } fontPreset)
        {
            wp["fontSize"] = fontPreset;
            classes.Add("has-" + fontPreset + "-font-size");
        }
        if (Text(normalized, "customFontSize") is { } size)
        {
            typography["fontSize"] = size;
            declarations.Add("font-size:" + size);
            if (button)
                classes.Add("has-custom-font-size");
        }
        foreach (var (key, property, _) in TypographyRules)
        {
            if (Text(normalized, key) is { } value)
            {
                typography[key] = value;
                declarations.Add(property + ":" + value);
            }
        }
        if (BlockTextFlow.ParseColumns(normalized["textColumns"]?.ToString()) is { } columns)
        {
            typography["textColumns"] = columns;
            declarations.Add("column-count:" + columns.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (colors.Count > 0)
            style["color"] = colors;
        if (typography.Count > 0)
            style["typography"] = typography;
        if (style.Count > 0)
            wp["style"] = style;
        if (button && buttonLink is not null)
        {
            if (Text(normalized, "buttonWidth") is { } buttonWidth)
            {
                style["dimensions"] = new JsonObject { ["width"] = buttonWidth };
                wp["style"] = style;
            }
            var nativeButton = Text(normalized, "tagName") == "button";
            // 按 WordPress save 的属性顺序重建元素，避免带出前台运行时属性。
            var saved = buttonLink.Owner!.CreateElement(nativeButton ? "button" : "a");
            saved.InnerHtml = buttonLink.InnerHtml;
            if (nativeButton)
                saved.SetAttribute("type", Text(normalized, "type") ?? "button");
            saved.SetAttribute("class", "wp-block-button__link " + string.Join(' ', classes.Where(value => value != custom && value != "has-custom-css").Append("wp-element-button")));
            if (declarations.Count > 0)
                saved.SetAttribute("style", string.Join(';', declarations));
            if (!nativeButton && buttonLink.GetAttribute("href") is { Length: > 0 } href)
                saved.SetAttribute("href", href);
            if (Text(normalized, "title") is { } title)
                saved.SetAttribute("title", title);
            if (!nativeButton)
            {
                if (block.GetString("target") is { } target)
                    saved.SetAttribute("target", target);
                if (ImageTransfer.Relation(block.GetString("rel"), saved.GetAttribute("target")) is { } rel)
                    saved.SetAttribute("rel", rel);
                else if (block.GetString("rel") == "")
                    saved.SetAttribute("rel", "");
            }
            var savedHtml = "<" + saved.LocalName + string.Concat(saved.Attributes.Select(attribute => " " + attribute.Name + "=\"" + WebUtility.HtmlEncode(attribute.Value) + "\"")) + ">" + saved.InnerHtml + "</" + saved.LocalName + ">";
            var wrapperClasses = "wp-block-button" + (custom is null ? "" : " " + custom) + (Text(normalized, "customCss") is null ? "" : " has-custom-css");
            var wrapperAnchor = Text(normalized, "anchor") is { } id ? " id=\"" + WebUtility.HtmlEncode(id) + "\"" : "";
            return (wp.Count == 0 ? null : wp.ToJsonString(), "<div" + wrapperAnchor + " class=\"" + WebUtility.HtmlEncode(wrapperClasses) + "\">" + savedHtml + "</div>");
        }
        var tag = group ? Text(normalized, "tagName") ?? "div" : pullquote ? "figure" : quote ? "blockquote" : list ? normalized["ordered"] is not null ? "ol" : "ul" : code ? "pre" : heading ? "h" + normalized["level"]!.GetValue<int>() : "p";
        var html = "<" + tag;
        if (list)
        {
            if (normalized["reversed"] is not null)
                html += " reversed";
            if (normalized["start"] is { } start)
                html += " start=\"" + start.GetValue<int>().ToString(CultureInfo.InvariantCulture) + "\"";
        }
        var anchor = Text(normalized, "anchor");
        if (anchor is not null)
        {
            wp["anchor"] = anchor;
            if (heading || code || list || quote)
                html += " id=\"" + WebUtility.HtmlEncode(anchor) + "\"";
        }
        if (list && declarations.Count > 0)
            html += " style=\"" + WebUtility.HtmlEncode(string.Join(';', declarations)) + "\"";
        if (classes.Count > 0)
            html += " class=\"" + WebUtility.HtmlEncode(string.Join(' ', classes)) + "\"";
        if (!heading && !code && !list && !quote && anchor is not null)
            html += " id=\"" + WebUtility.HtmlEncode(anchor) + "\"";
        if (!list && declarations.Count > 0)
            html += " style=\"" + WebUtility.HtmlEncode(string.Join(';', declarations)) + "\"";
        if (group)
        {
            if (Text(normalized, "ariaLabel") is { } label)
                html += " aria-label=\"" + WebUtility.HtmlEncode(label) + "\"";
            html += ">" + groupContent + "</" + tag + ">";
        }
        else if (quote)
        {
            html += pullquote ? "><blockquote>" + quoteContent + "</blockquote></figure>" : ">" + quoteContent + "</blockquote>";
        }
        else if (list)
        {
            html += ">" + listItems + "</" + tag + ">";
        }
        else if (code)
        {
            var language = Text(normalized, "language");
            // WordPress 的代码保存格式保护字面简码及单独成行的 URL。
            var content = (renderedCode ?? WebUtility.HtmlEncode(block.GetString("text") ?? "")).Replace("[", "&#91;", StringComparison.Ordinal);
            html += "><code" + (language is null ? "" : " class=\"language-" + WebUtility.HtmlEncode(language) + "\"") + ">" +
                IsolatedCodeUrl().Replace(content, "$1&#47;&#47;$2") + "</code></pre>";
        }
        else
        {
            html += ">" + block.GetString("text") + "</" + tag + ">";
        }
        return (wp.Count == 0 ? null : wp.ToJsonString(), html);

        void AddColor(string key, string wpKey, string property)
        {
            if (Text(normalized, key) is { } value)
            {
                colors[wpKey] = value;
                declarations.Add(property + ":" + value);
            }
        }
    }

    private static string? Text(JsonObject? attrs, string name) => attrs?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>将 WordPress、旧属性及保存 HTML 的边框收敛到 SDK 的安全记录。</summary>
    internal static void ImportBorders(JsonObject result, JsonObject? attrs, JsonObject? wp, IElement? element, string[] tokens)
    {
        foreach (var side in new[] { "", "top", "right", "bottom", "left" })
        {
            var key = "border" + (side.Length == 0 ? "" : char.ToUpperInvariant(side[0]) + side[1..]);
            var property = "border" + (side.Length == 0 ? "" : "-" + side);
            var source = attrs?[key] as JsonObject;
            var saved = side.Length == 0 ? wp : wp?[side] as JsonObject;
            var record = new JsonObject();
            var width = Text(source, "width") ?? Text(attrs, key + "Width") ?? Text(saved, "width") ?? Css(element, property + "-width");
            var line = Text(source, "style") ?? Text(attrs, key + "Style") ?? Text(saved, "style") ?? Css(element, property + "-style");
            var named = Text(attrs, key + "Color");
            if (side.Length == 0)
            {
                named ??= tokens.FirstOrDefault(static token => token.StartsWith("has-", StringComparison.Ordinal) && token.EndsWith("-border-color", StringComparison.Ordinal) && token.Length > 17)?[4..^13];
                if (named is not null && Slug().IsMatch(named))
                    named = "var:preset|color|" + named;
            }
            var color = Text(source, "color") ?? Text(attrs, "custom" + char.ToUpperInvariant(key[0]) + key[1..] + "Color") ?? named ?? Text(saved, "color") ?? Css(element, property + "-color");
            if (Preset(color, "color") is { } preset && Slug().IsMatch(preset))
                color = "var:preset|color|" + preset;
            if (BlockBorder.IsLength(width))
                record["width"] = width;
            if (BlockBorder.IsLineStyle(line))
                record["style"] = line;
            if (BlockBorder.Color(color) is not null)
                record["color"] = color;
            if (record.Count > 0)
                result[key] = record;
        }
        var radius = new JsonObject();
        foreach (var (key, property) in BorderCorners)
        {
            var value = Text(attrs?["borderRadius"] as JsonObject, key) ??
                (key == "all" ? Text(attrs, "borderRadius") ?? Text(wp, "radius") : Text(attrs, "border" + char.ToUpperInvariant(key[0]) + key[1..] + "Radius")) ??
                Text(wp?["radius"] as JsonObject, key) ?? Css(element, property);
            if (BlockBorder.IsLength(value))
                radius[key] = value;
        }
        if (radius.Count > 0)
            result["borderRadius"] = radius;
    }

    /// <summary>复用 SDK 的声明白名单和顺序，再改写 WordPress 的预设引用。</summary>
    internal static JsonObject ExportBorders(JsonObject normalized, JsonObject wp, List<string> classes, List<string> declarations)
    {
        using var json = JsonDocument.Parse(normalized.ToJsonString());
        var css = BlockBorder.Declarations(json.RootElement);
        var preset = Preset(Text(normalized["border"] as JsonObject, "color"), "color");
        if (css.ContainsKey("border-color"))
        {
            classes.Add("has-border-color");
            if (preset is not null)
            {
                wp["borderColor"] = preset;
                classes.Add("has-" + preset + "-border-color");
            }
        }
        foreach (var (property, value) in css)
        {
            if (property == "border-color" && preset is not null)
                continue;
            var colorPreset = Preset(value, "color");
            declarations.Add(property + ":" + (colorPreset is null ? value : "var(--wp--preset--color--" + colorPreset + ")"));
        }
        var result = new JsonObject();
        foreach (var side in new[] { "", "top", "right", "bottom", "left" })
        {
            var key = "border" + (side.Length == 0 ? "" : char.ToUpperInvariant(side[0]) + side[1..]);
            if (normalized[key] is not JsonObject edge)
                continue;
            var record = edge.DeepClone().AsObject();
            if (side.Length == 0)
            {
                foreach (var pair in record)
                {
                    if (!(pair.Key == "color" && preset is not null))
                        result[pair.Key] = pair.Value?.DeepClone();
                }
            }
            else
            {
                result[side] = record;
            }
        }
        if (normalized["borderRadius"] is JsonObject radius)
            result["radius"] = Text(radius, "all") is { } all && radius.Count == 1 ? JsonValue.Create(all) : radius.DeepClone();
        return result;
    }

    private static readonly (string Key, string Property)[] BorderCorners =
    [
        ("all", "border-radius"), ("topLeft", "border-top-left-radius"), ("topRight", "border-top-right-radius"),
        ("bottomLeft", "border-bottom-left-radius"), ("bottomRight", "border-bottom-right-radius"),
    ];

    private static string? Css(IElement? element, string property) => element?.GetAttribute("style")?.Split(';').Select(static declaration => declaration.Split(':', 2)).Where(pair => pair.Length == 2 && pair[0].Trim().Equals(property, StringComparison.OrdinalIgnoreCase)).Select(static pair => pair[1].Trim()).LastOrDefault();

    /// <summary>兼容 WordPress 注释、保存 HTML 与旧版本本站的预设变量。</summary>
    private static string? Preset(string? value, string category)
    {
        var comment = "var:preset|" + category + "|";
        var wp = "var(--wp--preset--" + category + "--";
        var np = "var(--np-" + category + "-";
        return value?.StartsWith(comment, StringComparison.Ordinal) == true ? value[comment.Length..] :
            value?.StartsWith(wp, StringComparison.Ordinal) == true && value.EndsWith(')') ? value[wp.Length..^1] :
            value?.StartsWith(np, StringComparison.Ordinal) == true && value.EndsWith(')') ? value[np.Length..^1] : null;
    }

    private static bool Generated(string token) => BlockCss.IsScopeClass(token) || token is "has-fit-text" or "wp-block-button" or "wp-block-button__link" or "wp-element-button" or "np-button" or "np-block-button" or "has-custom-font-size" || token is "alignwide" or "alignfull" or "wp-block-heading" or "wp-block-code" or "wp-block-list" or "np-list" or "np-block-list" or "np-code" or "np-block-code" or "np-paragraph" or "np-heading" or "np-block-paragraph" or "np-block-heading" or "has-custom-css" or "has-text-color" or "has-background" or "has-drop-cap" ||
        token.StartsWith("is-style-", StringComparison.Ordinal) || token.StartsWith("has-text-align-", StringComparison.Ordinal) ||
        token.StartsWith("has-margin-", StringComparison.Ordinal) || token.StartsWith("has-padding-", StringComparison.Ordinal) || token.StartsWith("has-", StringComparison.Ordinal) && (token.EndsWith("-color", StringComparison.Ordinal) || token.EndsWith("-gradient-background", StringComparison.Ordinal) || token.EndsWith("-font-size", StringComparison.Ordinal) || token.EndsWith("-font-family", StringComparison.Ordinal));

    // 顺序同 WordPress 保存到 style 属性中的排版声明。
    private static readonly (string Key, string Property, Regex Pattern)[] TypographyRules =
    [
        ("fontStyle", "font-style", FontStyle()), ("fontWeight", "font-weight", Weight()),
        ("letterSpacing", "letter-spacing", LetterSpacing()), ("lineHeight", "line-height", Number()),
        ("textDecoration", "text-decoration", Decoration()),
        ("textTransform", "text-transform", Transform()),
        ("textIndent", "text-indent", TextIndent()),
        ("writingMode", "writing-mode", WritingMode()),
    ];

    [GeneratedRegex(@"^([^\S\r\n]*https?:)//([^\s<""]+[^\S\r\n]*)(?=\r?$)", RegexOptions.Multiline | RegexOptions.CultureInvariant, 250)]
    private static partial Regex IsolatedCodeUrl();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_-]*\z")]
    private static partial Regex ClassToken();
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]*\z")]
    private static partial Regex Anchor();
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex Slug();
    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex Hex();
    [GeneratedRegex(@"\A(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex SignedLength();
    [GeneratedRegex(@"\A(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh))\z")]
    private static partial Regex FontSize();
    [GeneratedRegex(@"\A(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Length();
    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex BlockGapLength();
    [GeneratedRegex(@"\A(?:normal|italic)\z")]
    private static partial Regex FontStyle();
    [GeneratedRegex(@"\A(?:normal|bold|[1-9]\d{0,2}|1000)\z")]
    private static partial Regex Weight();
    [GeneratedRegex(@"\A(?:normal|0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex LetterSpacing();
    [GeneratedRegex(@"\A(?:none|underline|line-through)\z")]
    private static partial Regex Decoration();
    [GeneratedRegex(@"\A(?:none|uppercase|lowercase|capitalize)\z")]
    private static partial Regex Transform();
    [GeneratedRegex(@"\A(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|ch|%|vw|vh))\z")]
    private static partial Regex TextIndent();
    [GeneratedRegex(@"\A(?:horizontal-tb|vertical-rl|vertical-lr)\z")]
    private static partial Regex WritingMode();
    [GeneratedRegex(@"\A(?:\d+(?:\.\d+)?|\.\d+)\z")]
    private static partial Regex Number();
}
