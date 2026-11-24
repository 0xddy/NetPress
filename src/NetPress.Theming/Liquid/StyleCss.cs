using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetPress.Blocks;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 把合并后的 <c>styles</c> 编译成全局样式表（16「theme.json」）：全局（<c>color / typography</c> → <c>body</c>）、元素（<c>elements.link</c> → <c>a</c> ……）、区块（<c>blocks.core/quote</c> → <c>blockquote</c> ……）三级；
/// 值里引用的令牌名（调色板 / 字体 / 字号的 slug）换成 <c>var(--np-…)</c>，其余按 <see cref="TokenCss.Sanitize"/> 清洗。
/// </summary>
public static class StyleCss
{
    private static readonly Dictionary<string, string> ElementSelectors = new(StringComparer.Ordinal)
    {
        ["link"] = "a",
        ["heading"] = "h1,h2,h3,h4,h5,h6",
        ["h1"] = "h1",
        ["h2"] = "h2",
        ["h3"] = "h3",
        ["h4"] = "h4",
        ["h5"] = "h5",
        ["h6"] = "h6",
        ["button"] = "button,.button,input[type=submit],.np-button,.wp-element-button,.wp-block-button__link",
        ["caption"] = "figcaption",
        ["cite"] = "cite",
        ["code"] = "code",
    };

    private static readonly Dictionary<string, string> ElementColorAliases = new(StringComparer.Ordinal)
    {
        ["text"] = "color",
        ["background"] = "backgroundColor",
    };

    private static readonly Dictionary<string, string> BlockSelectors = new(StringComparer.Ordinal)
    {
        ["core/paragraph"] = ".np-block-paragraph",
        ["core/heading"] = ".np-block-heading",
        ["core/list"] = ".np-block-list",
        ["core/quote"] = ".np-block-quote",
        ["core/code"] = ".np-block-code",
        ["core/image"] = ".np-image",
        ["core/buttons"] = ".np-block-buttons",
        ["core/button"] = ".np-block-button",
        ["core/separator"] = ".np-block-separator",
        ["core/group"] = ".np-group",
        ["core/columns"] = ".np-columns",
        ["core/column"] = ".np-column",
        ["core/gallery"] = ".np-gallery",
        ["core/table"] = ".np-block-table>table",
        ["core/query"] = ".np-query",
        ["core/query-pagination"] = ".np-query-pagination",
        ["core/query-pagination-previous"] = ".np-query-pagination-previous",
        ["core/query-pagination-numbers"] = ".np-query-pagination-numbers",
        ["core/query-pagination-next"] = ".np-query-pagination-next",
        ["core/query-no-results"] = ".np-query-no-results",
        ["core/post-template"] = ".np-post-template",
        ["core/post-author-name"] = ".np-post-author-name",
        ["core/post-content"] = ".np-post-content",
        ["core/post-date"] = ".np-post-date",
        ["core/post-featured-image"] = ".np-post-featured-image",
        ["core/navigation"] = ".np-navigation",
        ["core/cover"] = ".np-cover",
        ["core/video"] = ".np-video",
        ["core/audio"] = ".np-audio",
        ["core/site-title"] = ".np-site-title",
        ["core/site-tagline"] = ".np-site-tagline",
        ["core/post-title"] = ".np-post-title",
        ["core/post-excerpt"] = ".np-post-excerpt",
        ["core/read-more"] = ".np-block-read-more",
        ["core/pullquote"] = ".np-block-pullquote",
        ["core/preformatted"] = ".np-block-preformatted",
        ["core/verse"] = ".np-block-verse",
        ["core/search"] = ".np-block-search",
        ["core/list-item"] = ".np-block-list-item",
        ["core/navigation-link"] = ":is(.np-block-navigation-link,.npe-navigation-link)",
        ["core/navigation-overlay-close"] = ".np-navigation__custom-close",
        ["core/social-links"] = ".np-social-links",
        ["core/details"] = ".wp-block-details",
    };

    private static readonly (string Key, string Property)[] BlockProperties = [
        ("minHeight", "min-height"), ("minWidth", "min-width"), ("aspectRatio", "aspect-ratio"),
        ("blockGap", "--np-child-block-gap"),
        ("gradient", "background-image"),
        ("marginTop", "margin-top"), ("marginRight", "margin-right"), ("marginBottom", "margin-bottom"), ("marginLeft", "margin-left"),
        ("paddingTop", "padding-top"), ("paddingRight", "padding-right"), ("paddingBottom", "padding-bottom"), ("paddingLeft", "padding-left"),
    ];

    /// <summary>允许的属性（驼峰 → CSS 属性名）与它引用的令牌种类。</summary>
    private static readonly Dictionary<string, (string Css, string? TokenPrefix)> Properties = new(StringComparer.Ordinal)
    {
        ["color"] = ("color", "color"),
        ["background"] = ("background-color", "color"),
        ["backgroundColor"] = ("background-color", "color"),
        ["borderColor"] = ("border-color", "color"),
        ["fontFamily"] = ("font-family", "font-family"),
        ["fontSize"] = ("font-size", "font-size"),
        ["fontWeight"] = ("font-weight", null),
        ["fontStyle"] = ("font-style", null),
        ["lineHeight"] = ("line-height", null),
        ["letterSpacing"] = ("letter-spacing", null),
        ["textDecoration"] = ("text-decoration", null),
        ["textTransform"] = ("text-transform", null),
        ["textAlign"] = ("text-align", null),
        ["textIndent"] = ("text-indent", null),
        ["textColumns"] = ("column-count", null),
        ["writingMode"] = ("writing-mode", null),
        ["border"] = ("border", "color"),
        ["borderTop"] = ("border-top", "color"),
        ["borderRight"] = ("border-right", "color"),
        ["borderBottom"] = ("border-bottom", "color"),
        ["borderLeft"] = ("border-left", "color"),
        ["borderWidth"] = ("border-width", null),
        ["borderStyle"] = ("border-style", null),
        ["borderRadius"] = ("border-radius", null),
        ["padding"] = ("padding", null),
        ["margin"] = ("margin", null),
        ["gap"] = ("gap", null),
        ["maxWidth"] = ("max-width", null),
        ["opacity"] = ("opacity", null),
        ["boxShadow"] = ("box-shadow", null),
    };

    /// <summary>编译。</summary>
    /// <param name="styles">合并后的 <c>styles</c>。</param>
    /// <param name="settings">合并后的 <c>settings</c>（用来认令牌名）。</param>
    /// <returns>样式表；没有任何规则为 <see langword="null"/>。</returns>
    public static string? Compile(JsonElement? styles, JsonElement? settings) => Compile(styles, settings, customCssLast: true);

    internal static string? Compile(JsonElement? styles, JsonElement? settings, bool customCssLast, JsonElement? userStyles = null, string? inheritedCss = null)
    {
        if (styles is not { ValueKind: JsonValueKind.Object } root)
        {
            return null;
        }

        var tokens = TokenNames(settings);
        var css = new StringBuilder(1024);

        // 全局：color 与 typography → body
        var body = new List<string>();
        var layeredGradient = ReadGradient(StyleMerge.Get(root, "background.gradient"), tokens);
        if (root.TryGetProperty("color", out var color) && color.ValueKind == JsonValueKind.Object)
        {
            AppendDeclarations(body, color, tokens, new Dictionary<string, string>(StringComparer.Ordinal) { ["background"] = "background", ["text"] = "color" });
            // 历史 color.gradient 的优先级与旧站点一致，background.gradient 使用原版的独立背景层。
            if (layeredGradient is null)
                AppendGradient(body, StyleMerge.Get(color, "gradient"), tokens);
        }

        if (BlockBackground.Declarations(root) is { } siteBackground)
            body.Add(siteBackground);
        if (layeredGradient is not null)
        {
            var image = StyleMerge.Get(root, "backgroundImage") is { } description
                ? BlockBackground.CssValue("backgroundImage", description) : null;
            body.Add("background-image:" + (image is null ? layeredGradient : layeredGradient + ", " + image));
        }

        if (root.TryGetProperty("typography", out var typography) && typography.ValueKind == JsonValueKind.Object)
        {
            AppendDeclarations(body, typography, tokens, null);
        }

        if (StyleMerge.Get(root, "spacing.blockGap") is { ValueKind: JsonValueKind.String } gap)
        {
            body.Add("--np-style-block-gap:" + Resolve(gap.GetString()!, "spacing", tokens));
        }
        if (StyleMerge.Get(root, "spacing.padding") is { } rootPadding)
            AppendRootPadding(body, rootPadding, tokens);

        AppendRule(css, "body", body);

        if (root.TryGetProperty("elements", out var elements) && elements.ValueKind == JsonValueKind.Object)
        {
            foreach (var element in elements.EnumerateObject())
            {
                if (!ElementSelectors.TryGetValue(element.Name, out var selector) || element.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                AppendElementRule(css, selector, element.Value, tokens, StyleMerge.Get(userStyles, $"elements.{element.Name}.typography"));
                if (element.Value.TryGetProperty(":hover", out var hover) && hover.ValueKind == JsonValueKind.Object)
                {
                    var hoverSelector = string.Join(',', selector.Split(',').Select(static part => part + ":where(:hover)"));
                    AppendElementRule(css, hoverSelector, hover, tokens);
                }
            }
        }

        if (root.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Object)
        {
            foreach (var block in blocks.EnumerateObject())
            {
                if (block.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var selector = SelectorFor(block.Name);
                if (selector is null)
                {
                    continue;
                }

                var declarations = new List<string>();
                AppendDeclarations(declarations, block.Value, tokens, null);
                if (block.Name == "core/navigation")
                {
                    var navigationGap = block.Value.TryGetProperty("blockGap", out var directGap) ? directGap : StyleMerge.Get(block.Value, "spacing.blockGap");
                    if (navigationGap is { ValueKind: JsonValueKind.String } suppliedGap)
                    {
                        var rawGap = suppliedGap.GetString()!;
                        const string nativePreset = "var:preset|spacing|";
                        var resolvedGap = Resolve(rawGap.StartsWith(nativePreset, StringComparison.Ordinal) ? rawGap[nativePreset.Length..] : rawGap, "spacing", tokens);
                        if (BlockGlobalStyles.Accepts("blockGap", resolvedGap))
                        {
                            // 布局的默认值引用此变量；局部作者间距仍由自身布局规则覆盖。
                            declarations.Add("--np-style-block-gap:" + resolvedGap);
                        }
                    }
                }
                if (BlockGlobalStyles.Supports(block.Name))
                    AppendManagedDeclarations(declarations, block.Name, block.Value);
                if (block.Name == "core/table")
                {
                    // 表格的主题间距仍属于外壳，不能随文字/颜色落进 table 或图注。
                    var spacing = declarations.Where(IsSpacing).ToList();
                    AppendRule(css, ".np-block-table", spacing);
                    declarations.RemoveAll(IsSpacing);
                }
                AppendBlockRule(css, block.Name, selector, block.Value, declarations);
                if (block.Name == "core/button" && block.Value.TryGetProperty("width", out var width) && width.ValueKind == JsonValueKind.String &&
                    BlockButtonWidth.BoxStyle(width.GetString(), ThemePalette.ReadButtonWidths(settings), global: true) is { } buttonWidth)
                {
                    AppendRule(css, ".np-block-button-box", [buttonWidth]);
                }
                if (block.Name == "core/quote" && StyleMerge.Get(block.Value, "elements") is { } quoteElements)
                {
                    if (BlockElements.ThemeStyles(quoteElements) is { Length: > 0 } quoteCss)
                        css.Append(quoteCss).Append('\n');
                }
                else
                {
                    AppendBlockElements(css, selector, block.Value);
                }
            }
        }

        // 用户的元素级设置盖住按钮块的主题默认值，块自身的作者设置仍优先。
        if (StyleMerge.Get(userStyles, "elements.button") is { ValueKind: JsonValueKind.Object } userButton)
        {
            var declarations = ElementDeclarations(userButton, tokens);
            if (StyleMerge.Get(userStyles, "blocks.core/button") is { ValueKind: JsonValueKind.Object } userBlock)
            {
                var local = ElementDeclarations(userBlock, tokens);
                AppendManagedDeclarations(local, "core/button", userBlock);
                var overridden = local.Select(static declaration => declaration[..declaration.IndexOf(':', StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
                declarations.RemoveAll(declaration => overridden.Contains(declaration[..declaration.IndexOf(':', StringComparison.Ordinal)]));
            }
            AppendRule(css, ".np-block-button", declarations);
        }

        var custom = root.TryGetProperty("css", out var rawCss) && rawCss.ValueKind == JsonValueKind.String
            ? rawCss.GetString()?.Trim() : null;
        if (!string.IsNullOrWhiteSpace(inheritedCss))
            css.Append(inheritedCss.Trim()).Append('\n');
        if (!customCssLast && string.IsNullOrWhiteSpace(inheritedCss) && !string.IsNullOrEmpty(custom))
            css.Append(custom).Append('\n');

        // 原版区块变体有由主题生成的默认规则。用户的独立变体与状态在这些规则之后合并，正文作者样式仍后置。
        var viewports = ThemePalette.ReadViewportBreakpoints(settings);
        if (root.TryGetProperty("blocks", out var scopedBlocks) && scopedBlocks.ValueKind == JsonValueKind.Object)
        {
            foreach (var block in scopedBlocks.EnumerateObject())
                AppendScopedBlock(css, block, tokens, settings, viewports);
        }

        if (root.TryGetProperty("blocks", out var customBlocks) && customBlocks.ValueKind == JsonValueKind.Object)
        {
            foreach (var block in customBlocks.EnumerateObject())
                AppendBlockCustomCss(css, block, viewports);
        }

        if (customCssLast && !string.IsNullOrEmpty(custom))
            css.Append(custom).Append('\n');

        return css.Length == 0 ? null : css.ToString();
    }

    private static void AppendRootPadding(List<string> body, JsonElement padding, Dictionary<string, HashSet<string>> tokens)
    {
        foreach (var side in new[] { "top", "right", "bottom", "left" })
        {
            var entry = padding.ValueKind == JsonValueKind.String ? padding : StyleMerge.Get(padding, side);
            if (entry is not { ValueKind: JsonValueKind.String } measurement)
                continue;
            var resolved = Resolve(measurement.GetString()!, "spacing", tokens);
            if (BlockCss.Length(resolved) is not { } value || value == "auto")
                continue;
            body.Add("--np-layout-padding-" + side + ":" + value);
            body.Add("padding-" + side + ":" + value);
            // 全宽区块的负边距需要与根容器使用同一个长度基准。
            if (side is "left" or "right" && value.EndsWith('%') &&
                decimal.TryParse(value[..^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var fraction))
            {
                body.Add($"--np-layout-padding-{side}-offset:calc({fraction.ToString(CultureInfo.InvariantCulture)} * var(--npe-preview-viewport-unit,1vw))");
            }
        }
    }

    private static void AppendBlockElements(StringBuilder css, string selector, JsonElement block)
    {
        if (StyleMerge.Get(block, "elements") is { } elements && BlockElements.Scoped(elements) is { } local)
        {
            // 祖先用零权重匹配，作者的局部元素类仍可覆盖；标题级别由 BlockElements 排在统称之后。
            css.Append(local.Stylesheet.Replace("." + local.ClassName, $":where({selector})", StringComparison.Ordinal)).Append('\n');
        }
    }

    private static void AppendBlockRule(StringBuilder css, string type, string selector, JsonElement block, List<string> declarations)
    {
        var indentAll = StyleMerge.Get(block, "textIndentAll");
        if (type == "core/paragraph" && (indentAll?.ValueKind == JsonValueKind.False ||
            indentAll is { ValueKind: JsonValueKind.String } flag && flag.GetString() == "false"))
        {
            var indent = declarations.Where(static value => value.StartsWith("text-indent:", StringComparison.Ordinal)).ToList();
            if (indent.Count > 0)
            {
                declarations.RemoveAll(static value => value.StartsWith("text-indent:", StringComparison.Ordinal));
                AppendRule(css, $"{SelectorFor(type)} + {selector}", indent);
            }
        }

        if (type == "core/cover" && declarations.Any(static value => value.StartsWith("aspect-ratio:", StringComparison.Ordinal)) &&
            !declarations.Any(static value => value.StartsWith("min-height:", StringComparison.Ordinal)))
        {
            declarations.Add("min-height:0");
        }

        if (type == "core/post-excerpt")
        {
            var columns = declarations.Where(static value => value.StartsWith("column-count:", StringComparison.Ordinal)).ToList();
            declarations.RemoveAll(static value => value.StartsWith("column-count:", StringComparison.Ordinal));
            AppendRule(css, selector + " > .np-post-excerpt__excerpt", columns);
        }

        if (type is "core/image" or "core/post-featured-image" or "core/avatar" or "core/icon")
        {
            var effects = declarations.Where(static value => value.StartsWith("border", StringComparison.Ordinal) ||
                value.StartsWith("box-shadow:", StringComparison.Ordinal)).ToList();
            if (type == "core/icon")
            {
                effects.AddRange(declarations.Where(static value => value.StartsWith("color:", StringComparison.Ordinal) ||
                    value.StartsWith("background", StringComparison.Ordinal) || value.StartsWith("padding", StringComparison.Ordinal)));
                if (StyleMerge.Get(block, "width") is { ValueKind: JsonValueKind.String } width && BlockBorder.IsLength(width.GetString()))
                    effects.Add("width:" + width.GetString());
            }
            foreach (var effect in effects)
                declarations.Remove(effect);
            AppendRule(css, type == "core/icon" ? selector + " > svg" : selector + " img", effects);
            if (type == "core/post-featured-image")
                AppendRule(css, selector + " .np-post-featured-image__overlay", effects.Where(static value => value.StartsWith("border", StringComparison.Ordinal)).ToList());
        }
        AppendRule(css, selector, declarations);
        if (StyleMerge.Get(block, "blockGap") is { ValueKind: JsonValueKind.String } gap &&
            BlockGlobalStyles.Accepts("blockGap", gap.GetString()))
        {
            if (type is "core/accordion" or "core/accordion-item" or "core/accordion-panel" or "core/tabs" or "core/tab-panel")
            {
                AppendRule(css, $":where({selector}) > * + *", ["margin-block-start:var(--np-child-block-gap,var(--np-finite-global-gap))"]);
            }
            if (type == "core/latest-posts")
            {
                AppendRule(css, selector + ":where(.is-grid)", ["gap:var(--np-child-block-gap,var(--np-style-block-gap))"]);
                AppendRule(css, selector + ":where(:not(.is-grid)) > li + li", ["margin-block-start:var(--np-child-block-gap,var(--np-style-block-gap))"]);
            }
        }
    }

    private static void AppendBlockCustomCss(StringBuilder css, JsonProperty block, IReadOnlyDictionary<string, string> viewports)
    {
        if (!BlockGlobalStyles.Supports(block.Name) || block.Value.ValueKind != JsonValueKind.Object)
            return;
        var selector = block.Name == "core/table" ? ".np-block-table" : SelectorFor(block.Name);
        if (selector is null)
            return;
        var scopes = new List<(string Selector, JsonElement Style)> { (selector, block.Value) };
        if (StyleMerge.Get(block.Value, "variations") is { ValueKind: JsonValueKind.Object } variations)
        {
            foreach (var variant in variations.EnumerateObject())
            {
                if (TokenCss.IsSlug(variant.Name) && variant.Value.ValueKind == JsonValueKind.Object)
                    scopes.Add((AddSelectorSuffix(selector, $":where(.is-style-{variant.Name})"), variant.Value));
            }
        }
        AppendLayer(scopes);
        foreach (var viewport in BlockGlobalStyles.Viewports)
        {
            if (!viewports.TryGetValue(viewport, out var maximum))
                continue;
            var items = scopes.Select(scope => (scope.Selector, Style: StyleMerge.Get(scope.Style, "@" + viewport)))
                .Where(static scope => scope.Style is { ValueKind: JsonValueKind.Object })
                .Select(static scope => (scope.Selector, scope.Style!.Value)).ToArray();
            if (items.Length == 0)
                continue;
            var mobile = viewports.GetValueOrDefault("mobile");
            var condition = viewport == "tablet" && mobile is not null ? $"({mobile} < width <= {maximum})" : $"(width <= {maximum})";
            var start = css.Length;
            css.Append("@media ").Append(condition).Append('{');
            var bodyStart = css.Length;
            AppendLayer(items);
            if (css.Length == bodyStart)
                css.Length = start;
            else
                css.Append("}\n");
        }

        void AppendLayer(IReadOnlyList<(string Selector, JsonElement Style)> items)
        {
            foreach (var (target, style) in items)
                AppendScope(target, style);
            if (block.Name != "core/button")
                return;
            foreach (var (target, style) in items)
            {
                foreach (var state in BlockGlobalStyles.States)
                {
                    if ((StyleMerge.Get(style, "states." + state) ?? StyleMerge.Get(style, ":" + state)) is not { } stateStyle)
                        continue;
                    var pseudo = AddSelectorSuffix(target, $":where(:{state})");
                    AppendScope($"{pseudo},:where([data-np-style-book-state=\"{state}\"]) {target}", stateStyle);
                }
            }
        }

        void AppendScope(string target, JsonElement styles)
        {
            if (StyleMerge.Get(styles, "css") is { ValueKind: JsonValueKind.String } raw &&
                raw.GetString() is { Length: > 0 and <= 8192 } rules && BlockGlobalStyles.IsScopedCss(rules))
            {
                css.Append("@scope (").Append(target).Append("){:scope{").Append(rules).Append("\n}}\n");
            }
        }
    }

    private static string AddSelectorSuffix(string selector, string suffix) =>
        string.Join(',', selector.Split(',').Select(part => part + suffix));

    private static void AppendManagedDeclarations(List<string> declarations, string type, JsonElement block)
    {
        foreach (var (key, property) in BlockProperties)
        {
            if ((type != "core/navigation" || key != "blockGap") && block.TryGetProperty(key, out var raw) &&
                raw.ValueKind == JsonValueKind.String && BlockGlobalStyles.Accepts(key, raw.GetString()))
            {
                declarations.Add((key == "blockGap" ? GapProperty(type) : property) + ":" + raw.GetString());
            }
        }
        if (type != "core/separator")
        {
            foreach (var (key, property) in BlockGlobalStyles.BorderCss)
            {
                if (!Properties.ContainsKey(key) && block.TryGetProperty(key, out var raw) && raw.ValueKind == JsonValueKind.String && BlockGlobalStyles.Accepts(key, raw.GetString()))
                    declarations.Add(property + ":" + raw.GetString());
            }
        }
        if (StyleMerge.Get(block, "background") is { } nestedBackground && BlockBackground.Declarations(nestedBackground) is { } nativeBackground)
            declarations.Add(nativeBackground);
        if (BlockBackground.Declarations(block) is { } background)
            declarations.Add(background);
        if (block.TryGetProperty("shadow", out var shadow) && shadow.ValueKind == JsonValueKind.String && BlockShadow.Css(shadow.GetString()) is { } boxShadow)
            declarations.Add("box-shadow:" + boxShadow);
        if (type == "core/buttons")
        {
            foreach (var (key, property) in new[] { ("rowGap", "row-gap"), ("columnGap", "column-gap") })
            {
                if (block.TryGetProperty(key, out var axis) && axis.ValueKind == JsonValueKind.String && BlockGlobalStyles.Accepts(key, axis.GetString()))
                    declarations.Add(property + ":" + axis.GetString());
            }
        }
    }

    private static string GapProperty(string type) => type switch
    {
        "core/columns" => "gap",
        "core/accordion" or "core/accordion-item" or "core/accordion-panel" or "core/tab-list" or "core/tabs" or "core/tab-panel" => "--np-finite-global-gap",
        "core/gallery" => "--np-gallery-gap-default",
        "core/cover" or "core/column" or "core/navigation" or "core/query-pagination" or "core/social-links" or "core/details" or
            "core/post-content" or "core/post-template" or "core/term-template" or "core/latest-posts" => "--np-style-block-gap",
        _ => "--np-child-block-gap",
    };

    private static void AppendScopedBlock(StringBuilder css, JsonProperty block, Dictionary<string, HashSet<string>> tokens,
        JsonElement? settings, IReadOnlyDictionary<string, string> viewports)
    {
        var type = block.Name;
        if (!BlockGlobalStyles.Supports(type) || block.Value.ValueKind != JsonValueKind.Object)
            return;
        var selector = SelectorFor(type);
        if (selector is null)
            return;

        var variants = block.Value.TryGetProperty("variations", out var declared) && declared.ValueKind == JsonValueKind.Object
            ? declared.EnumerateObject().Where(static variant => TokenCss.IsSlug(variant.Name) && variant.Value.ValueKind == JsonValueKind.Object).ToArray() : [];
        foreach (var variant in variants)
            AppendScopedAppearance(css, type, selector, variant.Value, tokens, variant.Name);
        if (type == "core/button")
        {
            AppendStates(css, selector, block.Value, tokens);
            foreach (var variant in variants)
                AppendStates(css, $"{selector}:where(.is-style-{variant.Name})", variant.Value, tokens);
        }

        var mobile = viewports.GetValueOrDefault("mobile");
        foreach (var viewport in BlockGlobalStyles.Viewports)
        {
            if (!viewports.TryGetValue(viewport, out var maximum))
                continue;
            var key = "@" + viewport;
            var start = css.Length;
            var condition = viewport == "tablet" && mobile is not null ? $"({mobile} < width <= {maximum})" : $"(width <= {maximum})";
            css.Append("@media ").Append(condition).Append('{');
            var bodyStart = css.Length;
            if (StyleMerge.Get(block.Value, key) is { ValueKind: JsonValueKind.Object } device)
            {
                AppendScopedAppearance(css, type, selector, device, tokens);
                if (type == "core/button" && StyleMerge.Get(device, "width") is { ValueKind: JsonValueKind.String } width &&
                    BlockButtonWidth.BoxStyle(width.GetString(), ThemePalette.ReadButtonWidths(settings), global: true) is { } buttonWidth)
                {
                    AppendRule(css, ".np-block-button-box", [buttonWidth]);
                }
            }
            foreach (var variant in variants)
            {
                if (StyleMerge.Get(variant.Value, key) is { ValueKind: JsonValueKind.Object } variationDevice)
                    AppendScopedAppearance(css, type, selector, variationDevice, tokens, variant.Name);
            }
            if (type == "core/button")
            {
                if (StyleMerge.Get(block.Value, key) is { ValueKind: JsonValueKind.Object } deviceStates)
                    AppendStates(css, selector, deviceStates, tokens);
                foreach (var variant in variants)
                {
                    if (StyleMerge.Get(variant.Value, key) is { ValueKind: JsonValueKind.Object } variationStates)
                        AppendStates(css, $"{selector}:where(.is-style-{variant.Name})", variationStates, tokens);
                }
            }
            if (css.Length == bodyStart)
                css.Length = start;
            else
                css.Append("}\n");
        }
    }

    private static void AppendScopedAppearance(StringBuilder css, string type, string selector, JsonElement style,
        Dictionary<string, HashSet<string>> tokens, string? variant = null)
    {
        // 保持默认、变体、状态规则的选择器权重一致，让作者的局部预设继续生效。
        var suffix = variant is null ? "" : $":where(.is-style-{variant})";
        var target = type == "core/table" ? ".np-block-table" + suffix + ">table" : selector + suffix;
        var declarations = new List<string>();
        AppendDeclarations(declarations, style, tokens, null);
        AppendManagedDeclarations(declarations, type, style);
        if ((type is "core/group" or "core/columns" or "core/column") && variant?.StartsWith("section-", StringComparison.Ordinal) == true)
        {
            var colors = declarations.Where(IsSectionColor).ToList();
            AppendRule(css, selector + $".is-style-{variant}", colors);
            declarations.RemoveAll(IsSectionColor);
        }
        if (type == "core/table")
        {
            var spacing = declarations.Where(IsSpacing).ToList();
            AppendRule(css, ".np-block-table" + suffix, spacing);
            declarations.RemoveAll(IsSpacing);
        }
        AppendBlockRule(css, type, target, style, declarations);
        AppendBlockElements(css, target, style);
    }

    private static bool IsSpacing(string declaration) => declaration.StartsWith("margin", StringComparison.Ordinal) || declaration.StartsWith("padding", StringComparison.Ordinal);

    private static bool IsSectionColor(string declaration) =>
        declaration.StartsWith("color:", StringComparison.Ordinal) || declaration.StartsWith("background-color:", StringComparison.Ordinal);

    private static void AppendStates(StringBuilder css, string selector, JsonElement block, Dictionary<string, HashSet<string>> tokens)
    {
        foreach (var state in BlockGlobalStyles.States)
        {
            var scoped = StyleMerge.Get(block, "states." + state) ?? StyleMerge.Get(block, ":" + state);
            if (scoped is not { ValueKind: JsonValueKind.Object } style)
                continue;
            var declarations = new List<string>();
            AppendDeclarations(declarations, style, tokens, null);
            AppendManagedDeclarations(declarations, "core/button", style);
            AppendRule(css, $"{selector}:where(:{state}),:where([data-np-style-book-state=\"{state}\"]) {selector}", declarations);
        }
    }

    /// <summary>
    /// 预设与对齐的类规则（核心默认，接在三级规则之后）：调色板每个槽出 <c>.has-{slug}-color</c> 与 <c>.has-{slug}-background-color</c>（指向
    /// <c>--np-color-{slug}</c> 令牌，所以换风格变体不用换样式表），间距每个槽出 <c>.has-padding-{slug}</c> 与四边的
    /// <c>.has-padding-{方向}-{slug}</c>、<c>.has-margin-{方向}-{slug}</c>，再加上 supports 包装会输出的对齐类（<c>.alignwide</c> 用 <c>layout.wideSize</c>，没写按 1200px）与
    /// <c>.has-text-align-*</c>。类选择器比 <c>styles</c> 里的元素 / 区块规则更具体或更靠后，所以编辑器里选的颜色与间距压得住主题默认；
    /// 主题自己的样式表（<c>assets/main.css</c>）在它之后加载，想改仍能改。
    /// </summary>
    /// <param name="settings">合并后的 <c>settings</c>。</param>
    /// <returns>样式表片段；一条规则都没有为 <see langword="null"/>。</returns>
    public static string? Presets(JsonElement? settings)
    {
        var css = new StringBuilder(1024);
        AppendInstalledFonts(css, settings);
        foreach (var preset in ThemePalette.ReadColorsForStyles(settings))
        {
            // 区段变体的颜色有两个类的权重，作者明确选择的预设也需要同等权重。
            if (preset.Slug != "text")
            {
                css.Append(".has-text-color.has-").Append(preset.Slug).Append("-color:where([class*=\"is-style-section-\"]),.has-")
                    .Append(preset.Slug).Append("-color{color:var(--np-color-").Append(preset.Slug).Append(")}\n");
            }
            css.Append(".has-background.has-").Append(preset.Slug).Append("-background-color:where([class*=\"is-style-section-\"]),.has-")
                .Append(preset.Slug).Append("-background-color{background-color:var(--np-color-").Append(preset.Slug).Append(")}\n");
        }

        foreach (var preset in ThemePalette.ReadGradients(settings, forStyles: true))
        {
            css.Append(".has-").Append(preset.Slug).Append("-gradient-background{background-image:var(--wp--preset--gradient--").Append(preset.Slug).Append(")}\n");
        }

        var spacingPresets = ThemePalette.Read(settings, ThemePalette.SpacingPath, "size");
        foreach (var preset in spacingPresets)
        {
            var size = TokenCss.Sanitize(preset.Value).Trim();
            if (size.Length == 0)
            {
                continue;
            }

            css.Append(".has-padding-").Append(preset.Slug).Append("{padding:").Append(size).Append("}\n");
        }

        // 对齐的默认留白让位于作者逐边设置的预设。
        css.Append(".alignleft{float:left}.alignleft:where(:not(.np-block-avatar)),:where(.np-block-avatar.alignleft){margin-right:1.5rem;margin-bottom:1rem}\n");
        css.Append(".alignright{float:right}.alignright:where(:not(.np-block-avatar)),:where(.np-block-avatar.alignright){margin-left:1.5rem;margin-bottom:1rem}\n");
        css.Append(".aligncenter{margin-left:auto;margin-right:auto;text-align:center}\n");
        // 独立边放在所有整体预设之后，避免主题预设的声明顺序覆盖某一边。
        foreach (var preset in spacingPresets)
        {
            var size = TokenCss.Sanitize(preset.Value).Trim();
            if (size.Length == 0)
            {
                continue;
            }

            foreach (var kind in new[] { "padding", "margin" })
            {
                foreach (var side in new[] { "top", "bottom", "left", "right" })
                {
                    css.Append(".has-").Append(kind).Append('-').Append(side).Append('-').Append(preset.Slug)
                        .Append('{').Append(kind).Append('-').Append(side).Append(':').Append(size).Append("}\n");
                }
            }
        }

        var wide = StyleMerge.Get(settings, "layout.wideSize") is { ValueKind: JsonValueKind.String } declared && TokenCss.Sanitize(declared.GetString()!).Trim() is { Length: > 0 } value
            ? value
            : "1200px";
        css.Append(".alignwide{max-width:").Append(wide).Append(";margin-left:auto;margin-right:auto}\n");
        css.Append(".alignfull{max-width:none;width:100%}\n");
        css.Append(".np-table .has-text-align-left,.has-text-align-left{text-align:left}\n");
        css.Append(".np-table .has-text-align-center,.has-text-align-center{text-align:center}\n");
        css.Append(".np-table .has-text-align-right,.has-text-align-right{text-align:right}\n");
        // 与 WordPress 段落区块一致，前台和画布共享首字下沉规则。
        css.Append(".has-drop-cap:not(:focus)::first-letter{float:left;font-size:8.4em;line-height:.68;font-weight:100;margin:.05em .1em 0 0;text-transform:uppercase;font-style:normal}\n");
        css.Append("[dir=rtl] .has-drop-cap:not(:focus)::first-letter{float:initial;margin-left:.1em}\n");
        css.Append("p.has-drop-cap.has-background{overflow:hidden}\n");
        css.Append(":where(p.has-background){padding:1.25em 2.375em}\n");
        css.Append(":where(p.has-text-color) a{color:inherit}\n");
        // 经典编辑器的段落缩进通过类名保存，步长与 WordPress 经典编辑器一致。
        for (var level = 1; level <= 8; level++)
        {
            css.Append(".has-classic-indent-").Append(level).Append("{margin-inline-start:").Append(level * 40).Append("px}\n");
        }
        return css.Length == 0 ? null : css.ToString();
    }

    /// <summary>内容哈希（SHA-256 前 16 个十六进制字符），样式表地址用。</summary>
    /// <param name="css">样式表。</param>
    /// <returns>哈希。</returns>
    public static string Hash(string css)
    {
        ArgumentNullException.ThrowIfNull(css);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(css)))[..16];
    }

    private static Dictionary<string, HashSet<string>> TokenNames(JsonElement? settings)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["color"] = ThemePalette.ReadColorsForStyles(settings).Select(static preset => preset.Slug).ToHashSet(StringComparer.Ordinal),
            ["gradient"] = ThemePalette.ReadGradients(settings, forStyles: true).Select(static preset => preset.Slug).ToHashSet(StringComparer.Ordinal),
            ["font-family"] = Slugs(StyleMerge.Get(settings, "typography.fontFamilies")),
            ["font-size"] = Slugs(StyleMerge.Get(settings, "typography.fontSizes")),
            ["spacing"] = ThemePalette.Read(settings, ThemePalette.SpacingPath, "size").Select(static preset => preset.Slug).ToHashSet(StringComparer.Ordinal),
        };
        return result;

        static HashSet<string> Slugs(JsonElement? array)
        {
            var slugs = new HashSet<string>(StringComparer.Ordinal);
            if (array is { ValueKind: JsonValueKind.Array } items)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String && TokenCss.IsSlug(slug.GetString()!))
                    {
                        slugs.Add(slug.GetString()!);
                    }
                }
            }

            return slugs;
        }
    }

    private static void AppendElementRule(StringBuilder css, string selector, JsonElement style, Dictionary<string, HashSet<string>> tokens,
        JsonElement? userTypography = null)
    {
        var declarations = ElementDeclarations(style, tokens);
        // 主题的旧式平面字段与作者的原生排版对象共存，作者的属性优先。
        if (userTypography is { ValueKind: JsonValueKind.Object } typography)
            AppendDeclarations(declarations, typography, tokens, null);
        AppendRule(css, selector, declarations);
    }

    private static List<string> ElementDeclarations(JsonElement style, Dictionary<string, HashSet<string>> tokens)
    {
        var declarations = new List<string>();
        AppendDeclarations(declarations, style, tokens, null);
        var color = StyleMerge.Get(style, "color");
        if (color is { ValueKind: JsonValueKind.Object } nested)
            AppendDeclarations(declarations, nested, tokens, ElementColorAliases);
        AppendGradient(declarations, StyleMerge.Get(color, "gradient") ?? StyleMerge.Get(style, "gradient"), tokens);
        return declarations;
    }

    private static void AppendGradient(List<string> declarations, JsonElement? gradient, Dictionary<string, HashSet<string>> tokens)
    {
        if (ReadGradient(gradient, tokens) is { } css)
            declarations.Add("background-image:" + css);
    }

    private static string? ReadGradient(JsonElement? gradient, Dictionary<string, HashSet<string>> tokens)
    {
        if (gradient is not { ValueKind: JsonValueKind.String } declared || declared.GetString() is not { } value)
            return null;
        const string preset = "var:preset|gradient|";
        if (value.StartsWith(preset, StringComparison.Ordinal) && tokens["gradient"].Contains(value[preset.Length..]))
            return "var(--wp--preset--gradient--" + value[preset.Length..] + ")";
        return BlockGradient.IsValid(value) ? value : null;
    }

    private static void AppendInstalledFonts(StringBuilder css, JsonElement? settings)
    {
        if (StyleMerge.Get(settings, ThemePalette.FontFamiliesPath) is not { ValueKind: JsonValueKind.Array } families)
            return;
        foreach (var family in families.EnumerateArray())
        {
            if (StyleMerge.Get(family, "slug") is not { ValueKind: JsonValueKind.String } key ||
                key.GetString() is not { Length: 32 } slug || !slug.StartsWith("np-font-", StringComparison.Ordinal) ||
                !slug[8..].All(char.IsAsciiHexDigitLower) ||
                StyleMerge.Get(family, "npInstalledFaces") is not { ValueKind: JsonValueKind.Array } faces)
            {
                continue;
            }
            foreach (var face in faces.EnumerateArray())
            {
                if (StyleMerge.Get(face, "id") is not { ValueKind: JsonValueKind.String } id ||
                    !Guid.TryParseExact(id.GetString(), "N", out var file) ||
                    StyleMerge.Get(face, "style") is not { ValueKind: JsonValueKind.String } style ||
                    style.GetString() is not ("normal" or "italic" or "oblique") ||
                    StyleMerge.Get(face, "weight") is not { ValueKind: JsonValueKind.Number } weight ||
                    !weight.TryGetInt32(out var min) || min is < 1 or > 1000 ||
                    StyleMerge.Get(face, "maxWeight") is not { ValueKind: JsonValueKind.Number } limit ||
                    !limit.TryGetInt32(out var max) || max < min || max > 1000)
                {
                    continue;
                }
                css.Append(CultureInfo.InvariantCulture, $"@font-face{{font-family:{slug};font-style:{style.GetString()};font-weight:{min}");
                if (max > min)
                    css.Append(CultureInfo.InvariantCulture, $" {max}");
                css.Append(CultureInfo.InvariantCulture, $";font-display:swap;src:url(\"/_np/theme-fonts/{file:N}\")}}\n");
            }
        }
    }

    private static void AppendDeclarations(List<string> declarations, JsonElement element, Dictionary<string, HashSet<string>> tokens, Dictionary<string, string>? aliases)
    {
        // 原生块级 typography 对象与本站既有平面字段并存，显式平面值（含 null）优先。
        IEnumerable<JsonProperty> nested = element.TryGetProperty("typography", out var typography) && typography.ValueKind == JsonValueKind.Object
            ? typography.EnumerateObject().Where(property => !element.TryGetProperty(property.Name, out _)) : [];
        foreach (var property in nested.Concat(element.EnumerateObject()))
        {
            var name = aliases is not null && aliases.TryGetValue(property.Name, out var alias) ? alias : property.Name;
            if (!Properties.TryGetValue(name, out var known))
            {
                continue;
            }

            var raw = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.GetRawText(),
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }
            if (name == "textIndent" && !BlockTextFlow.IsIndent(raw)
                || name == "textColumns" && BlockTextFlow.ParseColumns(raw) is null
                || name == "writingMode" && !BlockTextFlow.IsWritingMode(raw))
            {
                continue;
            }

            declarations.Add(known.Css + ":" + Resolve(raw, known.TokenPrefix, tokens));
        }
    }

    /// <summary>值里的令牌名换成 <c>var(--np-…)</c>：整个值是一个令牌名，或 border 简写里某个词是调色板 slug。</summary>
    private static string Resolve(string raw, string? prefix, Dictionary<string, HashSet<string>> tokens)
    {
        var value = TokenCss.Sanitize(raw).Trim();
        if (prefix is null || !tokens.TryGetValue(prefix, out var names))
        {
            return value;
        }

        var nativePrefix = "var:preset|" + prefix + "|";
        if (value.StartsWith(nativePrefix, StringComparison.Ordinal) && names.Contains(value[nativePrefix.Length..]))
            return $"var(--np-{prefix}-{value[nativePrefix.Length..]})";

        if (names.Contains(value))
        {
            return $"var(--np-{prefix}-{value})";
        }

        if (prefix == "color" && value.Contains(' ', StringComparison.Ordinal))
        {
            var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < words.Length; i++)
            {
                if (names.Contains(words[i]))
                {
                    words[i] = $"var(--np-color-{words[i]})";
                }
            }

            return string.Join(' ', words);
        }

        return value;
    }

    private static void AppendRule(StringBuilder css, string selector, List<string> declarations)
    {
        if (declarations.Count == 0)
        {
            return;
        }

        css.Append(selector).Append('{').Append(string.Join(';', declarations)).Append("}\n");
    }

    private static string? SelectorFor(string type) =>
        BlockSelectors.GetValueOrDefault(type) ?? BlockGlobalStyles.ExpandedSelector(type) ?? BlockSelector(type);

    private static string? BlockSelector(string type)
    {
        var builder = new StringBuilder(".np-block-", type.Length + 10);
        foreach (var c in type.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (c is '/' or '-' or '_' or '.')
            {
                builder.Append('-');
            }
            else
            {
                return null;
            }
        }

        return builder.ToString();
    }

    /// <summary>格式化数字（区域性无关）。</summary>
    internal static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
}
