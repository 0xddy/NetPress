using System.Globalization;
using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>显示当前查询实际匹配的总数，或本页显示的结果范围。</summary>
internal sealed class QueryTotalBlock : BlockRenderer
{
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (QueryPaginationState.From(context) is not { } state)
            return ValueTask.FromResult(Html.Empty);

        var result = state.Result;
        var translator = PostData.Translator(context.Services);
        var culture = CultureInfo.CurrentCulture;
        var total = result.Total.ToString(culture);
        string label;
        if (context.Block.GetString("displayType") == "range-display")
        {
            var first = result.Items.Count == 0 ? 0 : (long)(result.Page - 1) * result.PageSize + 1;
            var displayed = state.WordPress ? result.PageSize : result.Items.Count;
            var last = result.Items.Count == 0 ? 0 : Math.Min(first + displayed - 1, result.Total);
            label = first == last
                ? translator["QueryTotal.ResultAt", first.ToString(culture), total].Value
                : translator["QueryTotal.ResultRange", first.ToString(culture), last.ToString(culture), total].Value;
        }
        else
        {
            label = string.Format(culture, translator.TranslatePlural("QueryTotal.ResultCount", "QueryTotal.ResultCount", result.Total), total);
        }
        return ValueTask.FromResult(new Html($"<div{context.Wrapper("np-block-query-total wp-block-query-total")}>{Html.Escape(label)}</div>\n"));
    }
}
