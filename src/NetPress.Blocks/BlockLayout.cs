using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>把容器布局转换为作用于直接子区块的样式，避免嵌套容器继承外层的尺寸。</summary>
internal static partial class BlockLayout
{
    internal static string? FlexClasses(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty("layout", out var layout) || layout.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Field(string key) => layout.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (layout.TryGetProperty("type", out var type) && (type.ValueKind != JsonValueKind.String || type.GetString() != "flex"))
        {
            return null;
        }

        var classes = new List<string>();
        var justify = Field("justifyContent");
        if (justify is "left" or "center" or "right" or "space-between")
        {
            classes.Add($"is-content-justification-{justify}");
        }

        var vertical = Field("verticalAlignment");
        if (vertical is "top" or "center" or "bottom" or "stretch")
        {
            classes.Add($"are-vertically-aligned-{vertical}");
        }

        if (Field("orientation") == "vertical")
        {
            classes.Add("is-vertical");
        }

        if (Field("flexWrap") == "nowrap")
        {
            classes.Add("is-nowrap");
        }

        return classes.Count > 0 ? string.Join(' ', classes) : null;
    }

    internal sealed record Style(string ClassName, string Mode, string Css);

    internal readonly record struct GridSpan(int Columns, int Rows, int ColumnStart, int RowStart)
    {
        internal string ClassName => ColumnStart == 0 && RowStart == 0 ? $"np-grid-span-{Columns}-{Rows}" : $"np-grid-span-{Columns}-{Rows}-at-{ColumnStart}-{RowStart}";
    }

    internal static GridSpan? ReadSpan(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object)
            return null;
        attrs.TryGetProperty("gridSpan", out var span);
        attrs.TryGetProperty("gridPosition", out var position);
        var columns = Count(span, "columnSpan");
        var rows = Count(span, "rowSpan");
        var columnStart = Count(position, "columnStart");
        var rowStart = Count(position, "rowStart");
        return columns > 0 || rows > 0 || columnStart > 0 || rowStart > 0 ? new GridSpan(columns, rows, columnStart, rowStart) : null;
    }

    internal static string GridItemCss(string parentClass, JsonElement parentLayout, GridSpan span)
    {
        var selector = $".{parentClass}>.{span.ClassName}";
        var css = new StringBuilder(selector).Append('{');
        AppendTrack("grid-column", span.ColumnStart, span.Columns);
        AppendTrack("grid-row", span.RowStart, span.Rows);
        css.Append('}');
        var minimum = Length(Text(parentLayout, "minimumColumnWidth"));
        var lastColumn = (long)Math.Max(1, span.ColumnStart) + Math.Max(1, span.Columns) - 1;
        if ((span.Columns > 0 || span.ColumnStart > 0) && (minimum is not null || Count(parentLayout, "columnCount") == 0))
        {
            // WordPress 在容器容不下指定跨度时让子项占满已有列，避免产生隐式列。
            minimum ??= "12rem";
            var number = minimum.AsSpan().TrimEnd("abcdefghijklmnopqrstuvwxyz%");
            var sourceUnit = minimum[number.Length..];
            var unit = sourceUnit is "px" or "em" ? sourceUnit : "rem";
            var width = string.Concat(number, unit);
            var gap = unit == "px" ? "24px" : "1.5" + unit;
            var threshold = lastColumn == 1 ? $"2 * {width} + {gap} - 1{unit}" : $"{lastColumn} * {width} + {lastColumn - 1} * {gap}";
            css.Append(CultureInfo.InvariantCulture, $"@container (max-width:calc({threshold})){{{selector}{{grid-column:{(span.Columns > 1 ? "1/-1" : "auto")};grid-row:auto}}}}");
        }
        return css.ToString();

        void AppendTrack(string axis, int start, int size)
        {
            if (start == 0 && size == 0)
                return;
            css.Append(axis).Append(':');
            if (start > 0)
                css.Append(start.ToString(CultureInfo.InvariantCulture));
            if (start > 0 && size > 0)
                css.Append(" / ");
            if (size > 0)
                css.Append(CultureInfo.InvariantCulture, $"span {size}");
            css.Append(';');
        }
    }

    private static int Count(JsonElement obj, string key) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var n) && n > 0 ? n : 0;

    /// <summary>读取作者布局或仅用于呈现的属性默认值；网格子项与父布局必须使用同一份值。</summary>
    internal static JsonElement EffectiveLayout(BlockDefinition definition, JsonElement attrs)
    {
        var layout = attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("layout", out var value) ? value : default;
        if (layout.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined && definition.Attribute("layout")?.Default is { ValueKind: JsonValueKind.Object } fallback)
        {
            layout = fallback;
        }
        if (layout.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined && definition.Name == "core/post-template"
            && (Text(attrs, "className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("is-grid", StringComparer.Ordinal))
        {
            return JsonSerializer.SerializeToElement(new { type = "grid", minimumColumnWidth = "14rem" });
        }
        if (definition.Name == "core/post-template" && layout.ValueKind == JsonValueKind.Object && Text(layout, "type") == "grid"
            && !layout.TryGetProperty("columnCount", out _))
        {
            var fields = layout.EnumerateObject().ToDictionary(static property => property.Name, static property => property.Value);
            fields["columnCount"] = JsonSerializer.SerializeToElement(3);
            return JsonSerializer.SerializeToElement(fields);
        }
        if (definition.Name == "core/buttons")
        {
            if (layout.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return JsonSerializer.SerializeToElement(new { type = "flex" });
            }
            if (layout.ValueKind == JsonValueKind.Object && !layout.TryGetProperty("type", out _))
            {
                var fields = layout.EnumerateObject().ToDictionary(static property => property.Name, static property => property.Value);
                fields["type"] = JsonSerializer.SerializeToElement("flex");
                return JsonSerializer.SerializeToElement(fields);
            }
        }
        return layout;
    }

    internal static Style? Build(BlockDefinition definition, JsonElement attrs) =>
        Build(definition, attrs, EffectiveLayout(definition, attrs));

    internal static Style? Build(BlockDefinition definition, JsonElement attrs, JsonElement layout)
    {
        var supports = definition.Supports;
        var defaultGap = definition.Name switch
        {
            "core/post-template" => "var(--np-post-template-gap,1.25em)",
            "core/term-template" => "1.25em",
            _ => null,
        };
        if (!supports.Layout)
            return null;
        if (layout.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
            return null;
        if (layout.ValueKind == JsonValueKind.Object && layout.TryGetProperty("type", out var type) && type.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            return null;
        var mode = Text(layout, "type") ?? "default";
        if (mode == "flex")
        {
            var authoredGap = supports.BlockGap ? Gap(attrs) : null;
            return Flex(layout, authoredGap ?? defaultGap, inheritedGap: authoredGap is null,
                pagination: definition.Name == "core/query-pagination", navigation: definition.Name == "core/navigation");
        }
        if (mode == "grid")
            return Grid(layout, (supports.BlockGap ? Gap(attrs) : null) ?? defaultGap, definition.Name == "core/post-template");
        if (mode is not ("default" or "constrained"))
            return null;
        return Flow(supports, attrs, layout, mode, defaultGap);
    }

    private static Style Grid(JsonElement layout, string? spacing, bool postTemplate)
    {
        var gap = spacing ?? "var(--np-style-block-gap,1.2rem)";
        var count = Count(layout, "columnCount");
        var rows = count > 0 ? Count(layout, "rowCount") : 0;
        var minimum = Length(Text(layout, "minimumColumnWidth"));
        var stackOnPhone = postTemplate && count > 0 && minimum is null;
        var placement = layout.TryGetProperty("autoFit", out var autoFit) && autoFit.ValueKind == JsonValueKind.True ? "auto-fit" : "auto-fill";
        var track = $"min({minimum ?? "12rem"},100%)";
        if (count > 0 && minimum is not null)
            track = $"max({track},(100% - ({gap} * {count - 1})) / {count})";
        var columns = count > 0 && minimum is null ? $"repeat({count},minmax(0,1fr))" : $"repeat({placement},minmax({track},1fr))";
        var key = ClassName($"grid|{count}|{rows}|{minimum}|{placement}|{gap}" + (stackOnPhone ? "|post-template-compact" : ""));
        var css = new StringBuilder().Append('.').Append(key).Append("{display:grid;gap:").Append(gap)
            .Append(";grid-template-columns:").Append(columns);
        if (count == 0 || minimum is not null)
            css.Append(";container-type:inline-size");
        if (rows > 0)
            css.Append(CultureInfo.InvariantCulture, $";grid-template-rows:repeat({rows},minmax(1rem,auto))");
        css.Append('}');
        // 文章模板的固定列在手机上回到单列，自适应网格仍按最小列宽计算。
        if (stackOnPhone)
            css.Append("@media (max-width:600px){.").Append(key).Append("{grid-template-columns:1fr}}");
        return new Style(key, "grid", css.ToString());
    }

    private static Style Flex(JsonElement layout, string? spacing, bool inheritedGap, bool pagination, bool navigation)
    {
        var column = Text(layout, "orientation") == "vertical";
        var across = Text(layout, "justifyContent") switch
        {
            "center" => "center",
            "right" => "flex-end",
            "left" => "flex-start",
            "stretch" when column => "stretch",
            "space-between" when !column => "space-between",
            _ => column ? "flex-start" : "normal",
        };
        var down = Text(layout, "verticalAlignment") switch
        {
            "top" => "flex-start",
            "bottom" => "flex-end",
            "center" => "center",
            "space-between" when column => "space-between",
            "stretch" when !column => "stretch",
            _ => column ? "normal" : "center",
        };
        // 导航切到竖排时，菜单对齐也作用于主轴。已保存的显式竖向对齐仍可使用。
        if (navigation && column && down == "normal")
        {
            down = Text(layout, "justifyContent") switch
            {
                "center" => "center",
                "right" => "flex-end",
                "space-between" => "space-between",
                _ => "normal",
            };
        }
        var wrap = Text(layout, "flexWrap") == "nowrap" ? "nowrap" : "wrap";
        var flexGap = spacing ?? "var(--np-style-block-gap,.5em)";
        var rules = $"display:flex;flex-direction:{(column ? "column" : "row")};flex-wrap:{wrap};align-items:{(column ? across : down)};justify-content:{(column ? down : across)}";
        if (!inheritedGap)
            rules += ";gap:" + flexGap;
        // 两端分布的分页链接各占行边缘，设备布局覆盖也通过同一声明更新。
        if (pagination)
            rules += ";--np-query-pagination-edge-margin:" + (!column && across == "space-between" ? "auto" : "0px");
        // 原生默认间距使用零权重；主题的逐轴间距可以覆盖它，局部作者间距仍保留正常权重。
        var flexKey = ClassName($"flex|{(column ? "column" : "row")}|{wrap}|{across}|{down}|{flexGap}{(inheritedGap ? "|inherited" : "")}{(pagination ? "|query-pagination" : "")}");
        var css = $".{flexKey}{{{rules}}}" + (inheritedGap ? $":where(.{flexKey}){{gap:{flexGap}}}" : "");
        return new Style(flexKey, "flex", css);
    }

    private static Style Flow(BlockSupports supports, JsonElement attrs, JsonElement layout, string mode, string? defaultGap)
    {
        var content = Length(Text(layout, "contentSize"));
        var wide = Length(Text(layout, "wideSize"));
        var justify = Text(layout, "justifyContent");
        justify = justify is "left" or "right" ? justify : "center";
        var left = Padding(supports, attrs, "Left");
        var right = Padding(supports, attrs, "Right");
        var authoredGap = supports.BlockGap ? Gap(attrs) : null;
        var gap = authoredGap ?? defaultGap ?? "var(--np-style-block-gap,1.2rem)";

        // 固定顺序、仅 ASCII 的已校验值；前端使用同一编码，不依赖区块 ID 或请求次序。
        var signature = string.Join('|', mode, content ?? "", wide ?? "", justify, gap, left, right)
            + (authoredGap is not null ? "|authored-gap" : "");
        var key = ClassName(signature);
        var css = new StringBuilder('.' + key + ">*{--np-parent-block-gap:" + gap + ";");
        if (mode == "constrained")
        {
            css.Append("--np-parent-content:").Append(content ?? wide ?? "var(--np-layout-content,none)").Append(';');
            css.Append("--np-parent-wide:").Append(wide ?? content ?? "var(--np-layout-wide,none)").Append(';');
            css.Append("--np-parent-margin-left:").Append(justify == "left" ? "0" : "auto").Append(';');
            css.Append("--np-parent-margin-right:").Append(justify == "right" ? "0" : "auto").Append(';');
            css.Append("--np-parent-padding-left:").Append(left).Append(';');
            css.Append("--np-parent-padding-right:").Append(right).Append(';');
        }

        return new Style(key, mode == "default" ? "flow" : mode, css.Append(AuthoredFlowMargins(authoredGap is not null)).Append('}').ToString());
    }

    internal static string AuthoredFlowMargins(bool authored) => authored
        ? "--np-parent-flow-margin-start:var(--np-flow-first-child-margin,var(--np-parent-block-gap));--np-parent-flow-margin-end:0px"
        : "--np-parent-flow-margin-start:initial;--np-parent-flow-margin-end:initial";

    private static string ClassName(string signature) =>
        "np-layout-" + Convert.ToBase64String(Encoding.ASCII.GetBytes(signature)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string? Text(JsonElement attrs, string name) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Length(string? value) => value is not null && SafeLength().IsMatch(value) ? value : null;

    internal static string? Gap(JsonElement attrs)
    {
        var preset = Text(attrs, "blockGap");
        return preset is not null && Slug().IsMatch(preset) ? "var(--np-spacing-" + preset + ")" : Length(Text(attrs, "customBlockGap"));
    }

    internal static string? ButtonGaps(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty("buttonGap", out var gap))
            return null;
        var row = Spacing(Text(gap, "top"));
        var column = Spacing(Text(gap, "left"));
        return Pair(row, column);
    }

    internal static string? GapAxes(JsonElement attrs, bool gallery = false)
    {
        var scalar = Gap(attrs);
        var row = scalar;
        var column = scalar;
        if (attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("blockGap", out var gap) && gap.ValueKind == JsonValueKind.Object)
        {
            row = Spacing(Text(gap, "top"));
            column = Spacing(Text(gap, "left"));
        }
        var declarations = Pair(row, column);
        return gallery && column is not null ? declarations + ";--np-gallery-column-gap:" + column : declarations;
    }

    private static string? Pair(string? row, string? column) => (row, column) switch
    {
        (not null, not null) => $"row-gap:{row};column-gap:{column}",
        (not null, null) => "row-gap:" + row,
        (null, not null) => "column-gap:" + column,
        _ => null,
    };

    internal static string? Spacing(string? value)
    {
        const string prefix = "var:preset|spacing|";
        if (value is null || value.Length > 128)
            return null;
        if (value.StartsWith(prefix, StringComparison.Ordinal) && Slug().IsMatch(value[prefix.Length..]))
            return "var(--np-spacing-" + value[prefix.Length..] + ")";
        return Length(value);
    }

    internal static string? FlexItemCss(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty("flexItem", out var item))
            return null;
        var mode = Text(item, "selfStretch");
        if (mode == "fill")
            return "flex-grow:1";
        if (mode is not ("fixed" or "fixedNoShrink") || Spacing(Text(item, "flexSize")) is not { } basis)
            return null;
        return $"flex-basis:{basis};box-sizing:border-box" + (mode == "fixedNoShrink" ? ";flex-shrink:0" : "");
    }

    private static string Padding(BlockSupports supports, JsonElement attrs, string side)
    {
        if (!supports.Padding)
            return "0px";
        var preset = Text(attrs, "padding" + side);
        var custom = Text(attrs, "customPadding" + side);
        if (preset is null && custom is null)
            preset = Text(attrs, "padding");
        if (preset is not null && Slug().IsMatch(preset))
            return "var(--np-spacing-" + preset + ",0px)";
        return Length(custom) ?? "0px";
    }

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex SafeLength();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex Slug();
}
