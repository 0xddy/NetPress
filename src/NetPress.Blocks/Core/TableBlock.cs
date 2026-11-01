using System.Text;
using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>表格的一行。</summary>
/// <param name="Cells">单元格，按列顺序；每格是行内富文本（保存时按行内白名单清洗，渲染时原样输出）。</param>
public sealed record TableRow(IReadOnlyList<string>? Cells)
{
    /// <summary>按格顺序存储的可选对齐，null 表示继承。读取历史或扩展数据时只采用支持的方向。</summary>
    public JsonElement? Alignments { get; set; }
}

/// <summary>表格的属性。</summary>
/// <param name="Rows">行。</param>
/// <param name="HasHeader">第一行是表头。</param>
/// <param name="Caption">说明（行内富文本）。</param>
public sealed record TableAttrs(IReadOnlyList<TableRow>? Rows, bool? HasHeader, string? Caption);

/// <summary>
/// <c>core/table</c> 的渲染器：<c>&lt;table class="np-table"&gt;</c> + 可选 <c>&lt;caption&gt;</c>，
/// <c>hasHeader</c> 为真时第一行进 <c>&lt;thead&gt;</c>（<c>&lt;th&gt;</c>），其余进 <c>&lt;tbody&gt;</c>。
/// </summary>
/// <remarks>
/// <c>rows</c> 在定义里是「<see cref="BlockAttributeType.Record"/> 元素的数组」，每个元素的形状固定为
/// <c>{ "cells": [richtext, …] }</c>。这样 <see cref="BlockSanitizer"/> 能只凭定义（数组 + 对象元素）就认出表格型属性，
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

        var hasHeader = context.TypedAttrs.HasHeader == true;
        var html = new StringBuilder(128 + (rows.Count * 64));
        html.Append("<table").Append(context.Wrapper("np-table")).Append('>');
        if (context.TypedAttrs.Caption is { Length: > 0 } caption)
        {
            html.Append("<caption>").Append(caption).Append("</caption>");
        }

        html.Append('\n');
        if (hasHeader)
        {
            html.Append("<thead>\n");
            AppendRow(html, rows[0], "th");
            html.Append("</thead>\n");
        }

        html.Append("<tbody>\n");
        for (var i = hasHeader ? 1 : 0; i < rows.Count; i++)
        {
            AppendRow(html, rows[i], "td");
        }

        html.Append("</tbody>\n</table>\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }

    private static void AppendRow(StringBuilder html, TableRow row, string cell)
    {
        html.Append("<tr>");
        var alignments = row?.Alignments;
        var directions = alignments is { ValueKind: JsonValueKind.Array } values ? values.EnumerateArray() : default;
        foreach (var value in row?.Cells ?? [])
        {
            html.Append('<').Append(cell);
            if (alignments?.ValueKind == JsonValueKind.Array && directions.MoveNext() && directions.Current.ValueKind == JsonValueKind.String
                && directions.Current.GetString() is ("left" or "center" or "right") and var direction)
            {
                html.Append(" class=\"has-text-align-").Append(direction).Append('"');
            }

            html.Append('>').Append(value).Append("</").Append(cell).Append('>');
        }

        html.Append("</tr>\n");
    }
}
