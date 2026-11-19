using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks.Shortcodes;

namespace NetPress.Blocks;

public sealed partial class CoreBlockRenderer
{
    private sealed partial class Run
    {
        private readonly HashSet<string> _shortcodeIslands = new(StringComparer.Ordinal);

        public ValueTask<Html> CompleteShortcodesAsync(Html html) => ProcessShortcodesAsync(html, Context, mark: false);

        // 查询中的文章正文先按自己的文章身份执行；标记只在本次 Run 内有效，最终输出移除，外层不重复执行转义结果。
        private async ValueTask<Html> ProcessShortcodesAsync(Html html, IReadOnlyDictionary<string, object?> inherited, bool mark)
        {
            if (!Options.ProcessShortcodes || Options.Preview)
                return html;
            var protectedRegions = new Dictionary<string, string>(StringComparer.Ordinal);
            var prefix = "\u0001np_content_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + "_";
            var source = ShortcodeRegions().Replace(html.Value, match =>
            {
                if (!_shortcodeIslands.Contains(match.Groups["id"].Value))
                    return match.Value;
                var token = prefix + protectedRegions.Count.ToString(CultureInfo.InvariantCulture) + "\u0002";
                protectedRegions[token] = StripShortcodeRegions(match.Groups["body"].Value);
                return token;
            });
            var context = new BlockRenderContext(new Block { Type = "core/shortcode" },
                _owner._registry.Find("core/shortcode") ?? new BlockDefinition { Name = "core/shortcode", Title = "" }, [], inherited, _services, _cancellationToken, options: Options)
            {
                ContentRenderer = (tree, extra) => RenderContentAsync(tree, inherited, extra, Styles, hookAnchor: null),
            };
            var runtime = _services.GetService<IShortcodeRuntime>() ?? new ShortcodeRuntime(BuiltinShortcodes.Default);
            var rendered = (await runtime.RenderAsync(source, context).ConfigureAwait(false)).Value;
            Tags.UnionWith(context.CacheTags);
            if (protectedRegions.Count > 0)
            {
                var placeholders = new Regex(Regex.Escape(prefix) + @"[0-9]+\u0002", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
                rendered = placeholders.Replace(rendered, match => protectedRegions.GetValueOrDefault(match.Value, match.Value));
            }
            rendered = StripShortcodeRegions(rendered);
            if (mark && html.Value.Contains('[', StringComparison.Ordinal))
            {
                var id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
                _shortcodeIslands.Add(id);
                rendered = "<!--np-shortcodes:" + id + "-->" + rendered + "<!--/np-shortcodes:" + id + "-->";
            }
            return new Html(rendered);
        }

        private string StripShortcodeRegions(string html) => ShortcodeRegionMarkers().Replace(html,
            match => _shortcodeIslands.Contains(match.Groups["id"].Value) ? "" : match.Value);

        [GeneratedRegex(@"<!--np-shortcodes:(?<id>[a-f0-9]{32})-->(?<body>.*?)<!--/np-shortcodes:\k<id>-->", RegexOptions.Singleline | RegexOptions.CultureInvariant, 250)]
        private static partial Regex ShortcodeRegions();
        [GeneratedRegex(@"<!--/?np-shortcodes:(?<id>[a-f0-9]{32})-->", RegexOptions.CultureInvariant, 250)]
        private static partial Regex ShortcodeRegionMarkers();
    }
}
