using System.Text;
using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>表格的一行。</summary>
/// <param name="Cells">单元格，按列顺序；每格是行内富文本（保存时按行内白名单清洗，渲染时原样输出）。</param>
public sealed record TableRow(IReadOnlyList<string>? Cells)
{
    /// <summary>按格顺序存储的可选对齐，null 表示继承。读取历史或扩展数据时只采用支持的方向。</summary>
    public JsonElement? Alignments { get; set; }

    /// <summary>与实际单元格一一对应的可选跨度对象，使用 HTML 的 colspan、rowspan 名称。</summary>
    public JsonElement? Spans { get; set; }
}

/// <summary>表格的属性。</summary>
/// <param name="Rows">行。</param>
/// <param name="HasHeader">旧格式用这个值表示一行表头。</param>
/// <param name="Caption">说明（行内富文本）。</param>
public sealed record TableAttrs(IReadOnlyList<TableRow>? Rows, bool? HasHeader, string? Caption)
{
    /// <summary>表头行数。旧文档未声明时按 HasHeader 读一行。</summary>
    public int HeaderRowCount { get; set; }

    /// <summary>末尾属于页脚的行数；旧文档为零，允许多个页脚行。</summary>
    public int FooterRowCount { get; set; }

    /// <summary>固定列宽；旧文档未声明时保持自动列宽。</summary>
    public bool HasFixedLayout { get; set; }
}

/// <summary>
/// <c>core/table</c> 的渲染器：figure 外壳、内层 table 与可选 figcaption，
/// 表头行进 <c>&lt;thead&gt;</c>，正文行进 <c>&lt;tbody&gt;</c>，页脚行进 <c>&lt;tfoot&gt;</c>。
/// </summary>
/// <remarks>
/// <c>rows</c> 在定义里是「<see cref="BlockAttributeType.Record"/> 元素的数组」，每个元素的形状固定为
/// <c>{ "cells": [richtext, …] }</c>；可选的 alignments、spans 与实际存在的格按下标对应，完全被上方格覆盖的行保留空 cells。
/// 这样 <see cref="BlockSanitizer"/> 能只凭定义（数组 + 对象元素）就认出表格型属性，
/// 把每个 <c>cells</c> 里的字符串按行内白名单清洗——属性类型系统的 <c>items</c> 只能写一层，表达不了「数组的数组」，
/// 所以用这个约定代替嵌套类型。一行没有 <c>cells</c> 就当空行。
/// </remarks>
public sealed class TableBlock : BlockRenderer<TableAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<TableAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TypedAttrs?.Rows is not { Count: > 0 } rows)
        {
            return ValueTask.FromResult(Html.Empty);
        }

        var headerRows = Math.Min(Math.Min(rows.Count, 1000), Math.Max(context.TypedAttrs.HeaderRowCount, context.TypedAttrs.HasHeader == true ? 1 : 0));
        var footerRows = Math.Clamp(context.TypedAttrs.FooterRowCount, 0, Math.Min(1000, rows.Count - headerRows));
        var bodyEnd = rows.Count - footerRows;
        var appearance = TableAppearance.Build(context.Definition, context.Attrs);
        if (context.TypedAttrs.HasFixedLayout)
            appearance = appearance with { Style = (appearance.Style is { Length: > 0 } current ? current + ";" : "") + "table-layout:fixed" };
        var html = new StringBuilder(128 + (rows.Count * 64));
        html.Append("<figure").Append(context.Wrapper("np-block-table")).Append("><table")
            .Append(appearance.ToAttributes(context.TypedAttrs.HasFixedLayout ? "np-table has-fixed-layout" : "np-table")).Append('>');

        html.Append('\n');
        if (headerRows > 0)
        {
            html.Append("<thead>\n");
            for (var i = 0; i < headerRows; i++)
                AppendRow(html, rows[i], "th", headerRows - i);
            html.Append("</thead>\n");
        }

        html.Append("<tbody>\n");
        for (var i = headerRows; i < bodyEnd; i++)
        {
            AppendRow(html, rows[i], "td", bodyEnd - i);
        }

        html.Append("</tbody>\n");
        if (footerRows > 0)
        {
            html.Append("<tfoot>\n");
            for (var i = bodyEnd; i < rows.Count; i++)
                AppendRow(html, rows[i], "td", rows.Count - i);
            html.Append("</tfoot>\n");
        }
        html.Append("</table>");
        if (context.TypedAttrs.Caption is { Length: > 0 } caption)
            html.Append("<figcaption>").Append(caption).Append("</figcaption>");
        html.Append("</figure>\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }

    private static void AppendRow(StringBuilder html, TableRow row, string cell, int remainingRows)
    {
        html.Append("<tr>");
        var alignments = row?.Alignments;
        var directions = alignments is { ValueKind: JsonValueKind.Array } values ? values.EnumerateArray() : default;
        var spans = row?.Spans;
        var sizes = spans is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : default;
        foreach (var value in row?.Cells ?? [])
        {
            html.Append('<').Append(cell);
            if (alignments?.ValueKind == JsonValueKind.Array && directions.MoveNext() && directions.Current.ValueKind == JsonValueKind.String
                && directions.Current.GetString() is ("left" or "center" or "right") and var direction)
            {
                html.Append(" class=\"has-text-align-").Append(direction).Append('"');
            }

            if (spans?.ValueKind == JsonValueKind.Array && sizes.MoveNext() && sizes.Current.ValueKind == JsonValueKind.Object)
            {
                AppendSpan(html, sizes.Current, "colspan", 1000);
                AppendSpan(html, sizes.Current, "rowspan", Math.Min(remainingRows, 65534));
            }

            html.Append('>').Append(value).Append("</").Append(cell).Append('>');
        }

        html.Append("</tr>\n");
    }

    private static void AppendSpan(StringBuilder html, JsonElement span, string name, int maximum)
    {
        if (maximum > 1 && span.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count > 1)
        {
            html.Append(' ').Append(name).Append("=\"").Append(Math.Min(count, maximum).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('"');
        }
    }
}
