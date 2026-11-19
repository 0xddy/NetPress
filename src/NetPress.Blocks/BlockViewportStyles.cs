using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>将原生设备状态投影到既有的区块样式校验和布局规则。</summary>
internal static partial class BlockViewportStyles
{
    private const string Root = ".$block";
    private static readonly string[] Viewports = ["@mobile", "@tablet"];
    private static readonly string[] PseudoStates = [":hover", ":focus", ":focus-visible", ":active"];
    private static readonly string[] Typography =
        ["fontWeight", "fontStyle", "lineHeight", "letterSpacing", "textDecoration", "textTransform", "textIndent", "textColumns", "writingMode"];
    private static readonly string[] ContainerFields =
        ["orientation", "justifyContent", "verticalAlignment", "flexWrap", "contentSize", "wideSize", "columnCount", "minimumColumnWidth", "rowCount", "autoFit"];
    private static readonly string[] Sides = ["top", "right", "bottom", "left"];
    private static readonly (string Key, string Property)[] BackgroundFields =
        [("backgroundImage", "background-image"), ("backgroundSize", "background-size"), ("backgroundPosition", "background-position"),
         ("backgroundRepeat", "background-repeat"), ("backgroundAttachment", "background-attachment")];

    private sealed record Rule(string Selector, string Css, bool IsFallback = false);

    internal static (string ClassName, string Css)? Build(BlockDefinition definition, JsonElement attrs, IThemePalette? palette, bool preview)
    {
        var states = Value(attrs, "viewportStyles");
        if (states.ValueKind != JsonValueKind.Object)
            return null;

        var breakpoints = palette?.ViewportBreakpoints;
        var mobile = Breakpoint(breakpoints, "mobile", "480px");
        var tablet = Breakpoint(breakpoints, "tablet", "782px");
        var groups = new List<(string? Condition, IReadOnlyList<Rule> Rules)>();
        if (definition.Name == "core/button")
        {
            var defaults = new List<Rule>();
            foreach (var pseudo in PseudoStates)
                AddAppearance(defaults, definition, Value(states, pseudo), palette, pseudo);
            if (defaults.Count > 0)
                groups.Add((null, defaults));
        }
        Add("@mobile", mobile is null ? null : $"(width <= {mobile})");
        Add("@tablet", tablet is null ? null : mobile is null ? $"(width <= {tablet})" : $"({mobile} < width <= {tablet})");
        if (groups.Count == 0)
            return null;

        // WXR 去掉生成的类，只保留块注释中的设备和状态值。
        var hash = 14695981039346656037UL;
        foreach (var character in "viewport|" + string.Join('|', groups.Select(group =>
            group.Condition + string.Concat(group.Rules.Select(rule => rule.Selector + "{" + rule.Css + "}" + (rule.IsFallback ? "~" : ""))))))
        {
            hash = unchecked((hash ^ character) * 1099511628211UL);
        }
        var className = "np-custom-css-" + hash.ToString("x16", CultureInfo.InvariantCulture);
        var css = new StringBuilder();
        foreach (var (condition, rules) in groups)
        {
            var selector = "." + className;
            if (condition is null)
            {
                Append("", selector, "");
                continue;
            }
            Append("@media ", preview ? selector + ":not(.npe-canvas *)" : selector, "");
            if (preview)
                Append("@container npe-canvas-width ", selector, ".npe-canvas ");

            void Append(string query, string block, string prefix)
            {
                if (condition is not null)
                {
                    css.Append(query).Append(query.StartsWith("@container", StringComparison.Ordinal)
                        ? ContainerBreakpointUnit().Replace(condition, "rem") : condition).Append('{');
                }
                foreach (var rule in rules)
                {
                    css.Append(prefix).Append(rule.Selector.Replace("," + Root, "," + prefix + Root, StringComparison.Ordinal)
                        .Replace(Root, block, StringComparison.Ordinal))
                        .Append('{').Append(rule.IsFallback ? rule.Css : Important(rule.Css)).Append('}');
                }
                if (condition is not null)
                    css.Append('}');
            }
        }
        return (className, css.ToString());

        void Add(string key, string? condition)
        {
            if (condition is null || Value(states, key) is not { ValueKind: JsonValueKind.Object } state)
                return;
            var rules = new List<Rule>();
            AddAppearance(rules, definition, state, palette, "");
            AddLayout(rules, definition, attrs, state);
            if (definition.Name == "core/button")
            {
                foreach (var pseudo in PseudoStates)
                    AddAppearance(rules, definition, Value(state, pseudo), palette, pseudo);
            }
            if (rules.Count > 0)
                groups.Add((condition, rules));
        }
    }

    internal static bool HasButtonWidth(JsonElement attrs)
    {
        var states = Value(attrs, "viewportStyles");
        return PseudoStates.Any(pseudo => BlockButtonWidth.IsValid(Width(Value(states, pseudo)))) || Viewports.Any(viewport =>
        {
            var state = Value(states, viewport);
            return BlockButtonWidth.IsValid(Width(state)) ||
                PseudoStates.Any(pseudo => BlockButtonWidth.IsValid(Width(Value(state, pseudo))));
        });
    }

    private static string? Breakpoint(IReadOnlyDictionary<string, string>? configured, string device, string fallback)
    {
        if (configured is null)
            return fallback;
        return configured.TryGetValue(device, out var size) && BreakpointLength().IsMatch(size) ? size : null;
    }

    [GeneratedRegex(@"\A(?:[0-9]+|[0-9]*\.[0-9]+)(?:px|em|rem)\z")]
    private static partial Regex BreakpointLength();

    // 容器查询中的 em 原本会随编辑器容器字号变化，使用根字号复现 iframe 的媒体查询。
    [GeneratedRegex(@"(?<=[0-9])em\b")]
    private static partial Regex ContainerBreakpointUnit();

    private static string Important(string css) => string.Join(';',
        css.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(static declaration => declaration + "!important"));

    private static void AddAppearance(List<Rule> rules, BlockDefinition definition, JsonElement state, IThemePalette? palette, string pseudo)
    {
        if (state.ValueKind != JsonValueKind.Object)
            return;
        var supports = definition.Supports;
        var selector = Root + pseudo;
        var table = definition.Name == "core/table";
        var featured = definition.Name == "core/post-featured-image";
        var avatar = definition.Name == "core/avatar";
        var contentSelector = table ? selector + ">table" : selector;
        var projected = Project(state);
        var attrs = JsonSerializer.SerializeToElement(projected, BlockRenderer.JsonOptions);
        var declarations = new List<string>();
        // 设备与交互状态的显式字号直接输出，预设仍引用主题令牌。
        Add(BlockTypography.Build(supports, attrs));
        Add(BlockColors.Build(definition, attrs, [], inlinePresets: true));
        var spacingClasses = new List<string>();
        var spacing = BlockSpacing.Build(supports, attrs, spacingClasses, inlinePresets: true, table: table);
        if (table && spacing is not null)
            rules.Add(new Rule(selector, spacing));
        else
            Add(spacing);
        if (spacingClasses.Contains(BlockSpacing.InlinePaddingClass, StringComparer.Ordinal))
            rules.Add(new Rule(selector + ">*", "--np-parent-inline-size:100%"));
        Add(BlockDimensions.Build(supports, attrs));
        if (definition.Attribute("backgroundImage") is not null)
        {
            var background = Value(state, "background");
            foreach (var (key, property) in BackgroundFields)
            {
                if (BlockBackground.CssValue(key, Value(background, key)) is { } value)
                    Add(property + ":" + value.Replace(";", "\\3b ", StringComparison.Ordinal));
            }
        }
        if ((definition.Attribute("elements") is not null || supports.ElementColors.Count > 0) &&
            BlockElements.Scoped(Value(state, "elements")) is { } elements)
        {
            foreach (var rule in elements.Stylesheet.Split('}', StringSplitOptions.RemoveEmptyEntries))
            {
                var body = rule.IndexOf('{', StringComparison.Ordinal);
                rules.Add(new Rule(rule[..body].Replace("." + elements.ClassName, selector, StringComparison.Ordinal),
                    rule[(body + 1)..].Replace("var(--np-gradient-", "var(--wp--preset--gradient--", StringComparison.Ordinal)));
            }
        }
        if (ImageEffects.SupportsBorder(definition))
        {
            var borderSelector = featured ? selector + " :is(img,.np-post-featured-image__overlay)"
                : avatar || ImageEffects.TargetsImage(definition.Name) ? selector + " img" : contentSelector;
            AddBorder(rules, borderSelector, attrs, preserveInlineStyle: table || featured || avatar || definition.Name is
                "core/post-excerpt" or "core/read-more" or "core/post-author" or "core/post-author-name" or "core/post-author-biography" or "core/post-terms");
        }
        if (supports.Shadow && BlockShadow.Css(Text(state, "shadow")) is { } shadow)
        {
            if (ImageEffects.TargetsImage(definition.Name))
                rules.Add(new Rule(selector + " img", "box-shadow:" + shadow));
            else
                Add("box-shadow:" + shadow);
        }
        if (declarations.Count > 0)
            rules.Add(new Rule(contentSelector, string.Join(';', declarations)));
        if (definition.Name == "core/button" && BlockButtonWidth.BoxStyle(Width(state), palette?.ButtonWidths) is { } width)
            rules.Add(new Rule(".np-button-box:has(>" + selector + ")", width));

        void Add(string? css)
        {
            if (css is not null)
                declarations.Add(css);
        }
    }

    private static void AddLayout(List<Rule> rules, BlockDefinition definition, JsonElement attrs, JsonElement state)
    {
        var layout = Value(state, "layout");
        var spacing = Value(state, "spacing");
        var gap = Value(spacing, "blockGap");
        var patch = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (gap.ValueKind == JsonValueKind.String)
            ProjectPreset(patch, "blockGap", "customBlockGap", "spacing", gap.GetString());
        var padding = Value(spacing, "padding");
        ProjectSpacing(patch, "padding", padding);

        var supports = definition.Supports;
        var effective = BlockLayout.EffectiveLayout(definition, attrs);
        var fields = Object(effective);
        foreach (var key in ContainerFields)
        {
            if (Has(layout, key))
                fields[key] = Value(layout, key);
        }
        var changesContainer = ContainerFields.Any(key => Has(layout, key));
        var navigation = definition.Name == "core/navigation";
        var container = definition.Name switch
        {
            "core/cover" => Root + ">.np-cover__inner",
            "core/navigation" => Root + ">.np-navigation__list",
            _ => Root,
        };
        // 前台打开默认菜单时会移动列表。只给这个列表补间距、换行和覆盖层对齐。
        const string navigationOverlay = Root + ">.np-navigation__dialog>.np-navigation__list";
        var itemSelector = definition.Name == "core/button" ? ".np-button-box:has(>" + Root + ")" : Root;
        if (supports.Layout && (changesContainer || patch.Count > 0 || gap.ValueKind == JsonValueKind.Null))
        {
            var flat = Object(attrs);
            if (gap.ValueKind is JsonValueKind.String or JsonValueKind.Null)
            {
                flat.Remove("blockGap");
                flat.Remove("customBlockGap");
            }
            foreach (var (key, value) in patch)
            {
                flat.Remove(key.StartsWith("custom", StringComparison.Ordinal)
                    ? char.ToLowerInvariant(key[6]) + key[7..]
                    : "custom" + Capitalize(key));
                flat[key] = value;
            }
            var baseline = BlockLayout.Build(definition, attrs, effective);
            var changed = BlockLayout.Build(definition, JsonSerializer.SerializeToElement(flat, BlockRenderer.JsonOptions),
                JsonSerializer.SerializeToElement(fields, BlockRenderer.JsonOptions));
            if (changed is not null)
            {
                var before = LayoutDeclarations(baseline);
                var after = LayoutDeclarations(changed);
                var differences = after.Where(item => before.GetValueOrDefault(item.Key) != item.Value || ExplicitLayoutRule(layout, item.Key))
                    .ToDictionary(static item => item.Key, static item => item.Value, StringComparer.Ordinal);
                if (before.ContainsKey("grid-template-rows") && !after.ContainsKey("grid-template-rows"))
                    differences["grid-template-rows"] = "none";
                if (before.ContainsKey("container-type") && !after.ContainsKey("container-type"))
                    differences["container-type"] = "normal";
                if (gap.ValueKind == JsonValueKind.Null && before.ContainsKey("gap") && !after.ContainsKey("gap"))
                    differences["gap"] = navigation ? "var(--np-style-block-gap,1.2rem)" : "var(--np-style-block-gap,.5em)";
                if (differences.Count > 0)
                {
                    rules.Add(new Rule(changed.Mode is "flow" or "constrained" ? container + ">*" : container,
                        string.Join(';', differences.Select(static item => item.Key + ":" + item.Value))));
                }
                if (navigation)
                {
                    // 外层与内联列表使用同一设备布局，拉伸的导航可以把空间交给列表。
                    var wrapper = differences.Where(static item => item.Key is "flex-direction" or "flex-wrap" or "align-items" or "justify-content");
                    var wrapperCss = string.Join(';', wrapper.Select(static item => item.Key + ":" + item.Value));
                    if (wrapperCss.Length > 0)
                        rules.Add(new Rule(Root, wrapperCss));
                    var overlay = differences.Where(static item => item.Key is "gap" or "flex-wrap")
                        .Select(static item => item.Key + ":" + item.Value).ToList();
                    if (Has(layout, "justifyContent"))
                    {
                        var alignment = Text(layout, "justifyContent") switch
                        {
                            "center" => "center",
                            "right" => "flex-end",
                            "space-between" => "normal",
                            _ => "flex-start",
                        };
                        overlay.Add("--np-navigation-overlay-align:" + alignment);
                    }
                    if (overlay.Count > 0)
                        rules.Add(new Rule(navigationOverlay, string.Join(';', overlay)));
                }
                if (definition.Name == "core/buttons" && Has(layout, "orientation"))
                {
                    var width = Text(layout, "orientation") == "vertical"
                        ? "var(--np-button-vertical,var(--np-button-width,auto))" : "var(--np-button-width,auto)";
                    rules.Add(new Rule(Root + ">.np-button-box", "width:" + width));
                }
            }
        }
        if (supports.BlockGap && gap.ValueKind == JsonValueKind.Object)
        {
            var top = NormalizePreset(Text(gap, "top"), "spacing");
            var left = NormalizePreset(Text(gap, "left"), "spacing");
            if (supports.Layout && (Text(effective, "type") is null or "default" or "constrained"))
            {
                if (BlockLayout.Spacing(top) is { } row)
                    rules.Add(new Rule(container + ">*", "--np-parent-block-gap:" + row + ";" + BlockLayout.AuthoredFlowMargins(true)));
            }
            else
            {
                var axes = JsonSerializer.SerializeToElement(new { blockGap = new { top, left } }, BlockRenderer.JsonOptions);
                if (BlockLayout.GapAxes(axes, definition.Name == "core/gallery") is { } values)
                    rules.Add(new Rule(navigation ? container + "," + navigationOverlay : container, values));
            }
        }
        else if (supports.BlockGap && !supports.Layout && BlockLayout.Spacing(NormalizePreset(Scalar(gap), "spacing")) is { } length)
        {
            var css = supports.BlockGapAxes ? "gap:" + length : "--np-child-block-gap:" + length;
            if (definition.Name == "core/gallery")
                css += ";--np-gallery-column-gap:" + length;
            rules.Add(new Rule(Root, css));
        }
        if (Has(layout, "selfStretch") || Has(layout, "flexSize"))
        {
            var child = Object(Value(attrs, "flexItem"));
            foreach (var key in new[] { "selfStretch", "flexSize" })
            {
                if (Has(layout, key))
                    child[key] = key == "flexSize" ? NormalizePreset(Text(layout, key), "spacing") : Value(layout, key);
            }
            var item = JsonSerializer.SerializeToElement(new { flexItem = child }, BlockRenderer.JsonOptions);
            var declarations = "flex-grow:0;flex-basis:auto;flex-shrink:1";
            if (BlockLayout.FlexItemCss(item) is { } flex)
                declarations += ";" + flex;
            rules.Add(new Rule(itemSelector, declarations));
        }
        AddTrack("column");
        AddTrack("row");

        void AddTrack(string axis)
        {
            var startKey = axis + "Start";
            var spanKey = axis + "Span";
            if (!Has(layout, startKey) && !Has(layout, spanKey))
                return;
            var start = Track(Has(layout, startKey) ? Value(layout, startKey) : Value(Value(attrs, "gridPosition"), startKey));
            var span = Track(Has(layout, spanKey) ? Value(layout, spanKey) : Value(Value(attrs, "gridSpan"), spanKey));
            var track = (start, span) switch
            {
                (not null, not null) => start + " / span " + span,
                (not null, null) => start,
                (null, not null) => "span " + span,
                _ => "auto",
            };
            rules.Add(new Rule(itemSelector, "grid-" + axis + ":" + track));
        }
    }

    private static bool ExplicitLayoutRule(JsonElement layout, string property) => property switch
    {
        "flex-direction" => Has(layout, "orientation"),
        "flex-wrap" => Has(layout, "flexWrap"),
        "align-items" or "justify-content" => Has(layout, "orientation") || Has(layout, "justifyContent") || Has(layout, "verticalAlignment"),
        "grid-template-columns" => Has(layout, "columnCount") || Has(layout, "minimumColumnWidth") || Has(layout, "autoFit"),
        "grid-template-rows" => Has(layout, "rowCount"),
        "--np-parent-content" or "--np-parent-wide" => Has(layout, "contentSize") || Has(layout, "wideSize"),
        "--np-parent-margin-left" or "--np-parent-margin-right" => Has(layout, "justifyContent"),
        _ => false,
    };

    private static Dictionary<string, string> LayoutDeclarations(BlockLayout.Style? style)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (style is null)
            return result;
        // 布局生成器只输出已校验的声明。Flex 的第二条规则保留缺省间距的低权重。
        var start = style.Css.IndexOf('{', StringComparison.Ordinal) + 1;
        var end = style.Css.IndexOf('}', start);
        foreach (var declaration in style.Css[start..end].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            result[declaration[..colon]] = declaration[(colon + 1)..];
        }
        return result;
    }

    private static void AddBorder(List<Rule> rules, string selector, JsonElement attrs, bool preserveInlineStyle)
    {
        var declarations = BlockBorder.Declarations(attrs);
        if (declarations.Count == 0)
            return;
        var result = declarations.Select(static item => item.Key + ":" + item.Value).ToList();
        // 设备值只改宽度或颜色时，缺省实线应让位于已有的边框样式。
        var fallbacks = preserveInlineStyle ? [] : result;
        foreach (var prefix in Sides.Select(static side => "border-" + side).Prepend("border"))
        {
            if (!declarations.ContainsKey(prefix + "-style") &&
                (declarations.ContainsKey(prefix + "-color") || declarations.ContainsKey(prefix + "-width")))
            {
                if (prefix == "border")
                    fallbacks.Insert(0, "border-style:solid");
                else
                    fallbacks.Add(prefix + "-style:solid");
            }
        }
        if (preserveInlineStyle && fallbacks.Count > 0)
            rules.Add(new Rule(selector, string.Join(';', fallbacks), IsFallback: true));
        rules.Add(new Rule(selector, string.Join(';', result)));
    }

    private static Dictionary<string, object?> Project(JsonElement state)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var typography = Value(state, "typography");
        foreach (var name in Typography)
        {
            if (Has(typography, name))
            {
                var value = Value(typography, name);
                result[name] = value.ValueKind == JsonValueKind.Number && name != "textColumns" ? value.GetRawText() : value;
            }
        }
        ProjectPreset(result, "fontSize", "customFontSize", "font-size", Text(typography, "fontSize"));
        if (Text(typography, "fontFamily") is { } family)
            result["fontFamily"] = Preset(family, "font-family") ?? family;

        var color = Value(state, "color");
        ProjectPreset(result, "textColor", "customTextColor", "color", Text(color, "text"));
        ProjectPreset(result, "backgroundColor", "customBackgroundColor", "color", Text(color, "background"));
        ProjectPreset(result, "gradient", "customGradient", "gradient", Text(color, "gradient"));
        var spacing = Value(state, "spacing");
        ProjectSpacing(result, "padding", Value(spacing, "padding"));
        ProjectSpacing(result, "margin", Value(spacing, "margin"));
        var dimensions = Value(state, "dimensions");
        foreach (var name in new[] { "minHeight", "minWidth", "aspectRatio" })
        {
            if (Text(dimensions, name) is { } value)
                result[name] = value;
        }

        var border = Value(state, "border");
        if (border.ValueKind == JsonValueKind.Object)
        {
            ProjectEdge(result, "border", border);
            foreach (var side in Sides)
                ProjectEdge(result, "border" + Capitalize(side), Value(border, side));
            var radius = Value(border, "radius");
            if (radius.ValueKind == JsonValueKind.Object)
                result["borderRadius"] = radius;
            else if (Scalar(radius) is { } all)
                result["borderRadius"] = new { all };
        }
        return result;
    }

    private static void ProjectEdge(Dictionary<string, object?> result, string key, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return;
        result[key] = new
        {
            color = NormalizePreset(Text(value, "color"), "color"),
            width = Text(value, "width"),
            style = Text(value, "style"),
        };
    }

    private static void ProjectSpacing(Dictionary<string, object?> result, string kind, JsonElement values)
    {
        foreach (var side in Sides)
        {
            var name = kind + Capitalize(side);
            ProjectPreset(result, name, "custom" + Capitalize(name), "spacing", Text(values, side) ?? Scalar(values));
        }
    }

    private static void ProjectPreset(Dictionary<string, object?> target, string presetKey, string customKey, string type, string? value)
    {
        if (value is null)
            return;
        if (Preset(value, type) is { } slug)
            target[presetKey] = slug;
        else
            target[customKey] = value;
    }

    private static string? NormalizePreset(string? value, string type) =>
        value is not null && Preset(value, type) is { } slug ? $"var:preset|{type}|{slug}" : value;

    private static string? Width(JsonElement state) => NormalizePreset(Text(Value(state, "dimensions"), "width"), "dimension");
    private static string Capitalize(string text) => char.ToUpperInvariant(text[0]) + text[1..];
    private static JsonElement Value(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;
    private static bool Has(JsonElement node, string key) => Value(node, key).ValueKind != JsonValueKind.Undefined;
    private static string? Text(JsonElement node, string name) => Scalar(Value(node, name));
    private static string? Scalar(JsonElement node) => node.ValueKind == JsonValueKind.String ? node.GetString() : null;
    private static string? Track(JsonElement node) =>
        node.ValueKind == JsonValueKind.Number && node.TryGetInt32(out var count) && count > 0 ? count.ToString(CultureInfo.InvariantCulture) : null;
    private static Dictionary<string, object?> Object(JsonElement node)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in node.EnumerateObject())
                result[field.Name] = field.Value;
        }
        return result;
    }

    private static string? Preset(string value, string type)
    {
        var native = "var:preset|" + type + "|";
        if (value.StartsWith(native, StringComparison.Ordinal))
            return value[native.Length..];
        var css = "var(--wp--preset--" + type + "--";
        return value.StartsWith(css, StringComparison.Ordinal) && value.EndsWith(')') ? value[css.Length..^1] : null;
    }
}
