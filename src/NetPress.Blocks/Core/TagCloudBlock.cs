using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>按数量选热门术语，按自然名称排序，再以原生对数刻度生成字号。</summary>
public sealed partial class TagCloudBlock : BlockRenderer
{
    private static readonly IComparer<byte[]> Names = Comparer<byte[]>.Create(CompareNames);

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.AddCacheTag(CacheTags.Terms);
        context.AddCacheTag(CacheTags.Contents);
        var name = context.Block.GetString("taxonomy") ?? "tag";
        if (context.Services.GetService<ITaxonomyRegistry>()?.Find(name) is not { } taxonomy ||
            context.Services.GetService<ITermStore>() is not { } store || context.Services.GetService<IPermalinkRouter>() is not { } router)
        {
            return Empty(context);
        }
        var result = await store.QueryAsync(TermQuery.For(name) with
        {
            HideEmpty = true,
            IncludeEmptyAncestors = taxonomy.Hierarchical,
            Order = TermOrder.CountDescending,
            PageSize = Math.Clamp(context.Block.GetInt32("numberOfTags", 45), 1, 100),
        }, context.CancellationToken).ConfigureAwait(false);
        var translator = PostData.Translator(context.Services);
        if (result.Items.Count == 0)
            return Empty(context);

        var links = result.Items.Select(term => (Term: term, Url: router.TermArchiveFor(term.Taxonomy, term.Slug), Name: Encoding.UTF8.GetBytes(term.Name)))
            .OrderBy(static item => item.Name, Names).ToArray();
        if (links.Any(static item => item.Url is null))
            return Empty(context);
        var smallest = Size(context.Block.GetString("smallestFontSize") ?? "8pt", 8);
        var largest = Size(context.Block.GetString("largestFontSize") ?? "22pt", 22);
        var unit = Unit().Match(context.Block.GetString("smallestFontSize") ?? "8pt") is { Success: true } match ? match.Groups[1].Value : "pt";
        var scaled = links.Select(static item => Scale(item.Term.Count)).ToArray();
        var minimum = scaled.Min();
        var spread = Math.Max(1, scaled.Max() - minimum);
        var fontSpread = largest - smallest;
        if (fontSpread < 0)
            fontSpread = 1;
        var step = fontSpread / spread;
        var showCount = context.Block.GetBoolean("showTagCounts");
        var aria = showCount || fontSpread != 0;
        var html = new StringBuilder("<p").Append(context.Wrapper("np-block-tag-cloud")).Append('>');
        for (var index = 0; index < links.Length; index++)
        {
            var term = links[index].Term;
            context.AddCacheTag("term:" + term.Id.ToString(CultureInfo.InvariantCulture));
            if (index > 0)
                html.Append('\n');
            html.Append("<a href=\"").Append(Html.Escape(links[index].Url!)).Append('"');
            if (links[index].Url == "#")
                html.Append(" role=\"button\"");
            html.Append(" class=\"tag-cloud-link tag-link-").Append(term.Id.ToString(CultureInfo.InvariantCulture)).Append(" tag-link-position-")
                .Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append("\" style=\"font-size:")
                .Append((smallest + (scaled[index] - minimum) * step).ToString("G15", CultureInfo.InvariantCulture)).Append(unit).Append(";\"");
            if (aria)
            {
                var count = string.Format(CultureInfo.CurrentCulture, translator.TranslatePlural("TagCloud.Items", "TagCloud.Items", term.Count), term.Count.ToString("N0", CultureInfo.CurrentCulture));
                html.Append(" aria-label=\"").Append(Html.Escape(term.Name + " (" + count + ")")).Append('"');
            }
            html.Append('>').Append(Html.Escape(term.Name));
            if (showCount)
                html.Append("<span class=\"tag-link-count\"> (").Append(term.Count.ToString(CultureInfo.InvariantCulture)).Append(")</span>");
            html.Append("</a>");
        }
        return new Html(html.Append("</p>\n").ToString());
    }

    private static double Scale(int count) => Math.Round(Math.Log10(Math.Max(count, 0) + 1d) * 100, MidpointRounding.AwayFromZero);

    private static Html Empty(BlockRenderContext context) => context.Options.Preview
        ? new Html($"<p{context.Wrapper("np-block-tag-cloud")}>{Html.Escape(PostData.Translator(context.Services)["TagCloud.Empty"].Value)}</p>\n") : Html.Empty;

    private static double Size(string text, double fallback) => Number().Match(text) is { Success: true } match &&
        double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && double.IsFinite(size) ? size : fallback;

    // PHP strnatcasecmp 按 UTF-8 字节和 ASCII 数字段比较；同键保留热门查询顺序。
    private static int CompareNames(byte[] left, byte[] right)
    {
        var a = 0;
        var b = 0;
        while (true)
        {
            while (a < left.Length && Space(left[a]))
                a++;
            while (b < right.Length && Space(right[b]))
                b++;
            if (a == left.Length || b == right.Length)
                return (left.Length - a).CompareTo(right.Length - b);
            if (Digit(left[a]) && Digit(right[b]))
            {
                var fraction = left[a] == '0' || right[b] == '0';
                var bias = 0;
                while (a < left.Length && b < right.Length && Digit(left[a]) && Digit(right[b]))
                {
                    var order = left[a].CompareTo(right[b]);
                    if (order != 0)
                    {
                        if (fraction)
                            return order;
                        if (bias == 0)
                            bias = order;
                    }
                    a++;
                    b++;
                }
                if (a < left.Length && Digit(left[a]))
                    return 1;
                if (b < right.Length && Digit(right[b]))
                    return -1;
                if (bias != 0)
                    return bias;
                continue;
            }
            var compare = Upper(left[a]).CompareTo(Upper(right[b]));
            if (compare != 0)
                return compare;
            a++;
            b++;
        }
    }

    private static bool Digit(byte value) => value is >= (byte)'0' and <= (byte)'9';
    private static bool Space(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\v' or (byte)'\f';
    private static byte Upper(byte value) => value is >= (byte)'a' and <= (byte)'z' ? (byte)(value - 32) : value;

    [GeneratedRegex(@"^[0-9.]+([a-z%]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unit();

    [GeneratedRegex(@"^\s*[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
