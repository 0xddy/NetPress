using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Localization;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>按原生保存正文和语言计数规则显示阅读时间或字数，预览包含尚未保存的正文。</summary>
public sealed class PostTimeToReadBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var content = await PostData.CurrentAsync(context).ConfigureAwait(false);
        if (content is null && !context.Options.Preview)
            return Html.Empty;
        var translator = PostData.Translator(context.Services);
        var type = translator["LatestPosts.WordCountType"].Value;
        var scope = context.Context.GetValueOrDefault(PostReadingScope.Key) as PostReadingScope ?? new PostReadingScope();
        var count = content is null ? 0 : scope.Count(context, content, type);
        var mode = context.Block.GetString("displayMode") ?? "time";
        var label = "";
        if (mode == "words")
        {
            var format = type == "words"
                ? translator.TranslatePlural("PostTimeToRead.Words", "PostTimeToRead.Words", count)
                : translator.TranslatePlural("PostTimeToRead.Characters", "PostTimeToRead.Characters", count);
            label = string.Format(CultureInfo.CurrentCulture, format, count.ToString("N0", CultureInfo.CurrentCulture));
        }
        else if (mode == "time")
        {
            var speed = context.Attrs.TryGetProperty("averageReadingSpeed", out var raw) && raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out var number) && double.IsFinite(number) && number > 0 ? number : 189d;
            // 导入的极端速率不能造成非有限分钟数或整数溢出；普通作者设置保持原始精度。
            if (!double.IsFinite(count / speed) || count / speed >= long.MaxValue / 2d)
                speed = 189d;
            var minutes = Math.Max(1L, (long)Math.Round(count / speed, MidpointRounding.AwayFromZero));
            if (context.Block.GetBoolean("displayAsRange", true))
            {
                var minimum = Math.Max(1L, (long)Math.Round(count / speed * .8, MidpointRounding.AwayFromZero));
                var maximum = Math.Max(1L, (long)Math.Round(count / speed * 1.2, MidpointRounding.AwayFromZero));
                if (minimum == maximum)
                    maximum++;
                label = translator["PostTimeToRead.Range", minimum.ToString(CultureInfo.InvariantCulture), maximum.ToString(CultureInfo.InvariantCulture)].Value;
            }
            else
            {
                label = string.Format(CultureInfo.CurrentCulture, translator.TranslatePlural("PostTimeToRead.Minutes", "PostTimeToRead.Minutes", minutes), minutes.ToString(CultureInfo.InvariantCulture));
            }
        }
        var classes = "np-post-time-to-read";
        if (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align)
            classes += " " + align;
        return new Html("<div" + context.Wrapper(classes) + ">" + Html.Escape(label) + "</div>\n");
    }
}

/// <summary>同次渲染复用同一内容快照的原始正文；同 ID 的草稿和查询存储快照保持隔离。</summary>
internal sealed class PostReadingScope
{
    internal const string Key = "netpress.postReadingScope";
    private readonly Dictionary<Content, Snapshot> _snapshots = new(ReferenceEqualityComparer.Instance);

    internal int Count(BlockRenderContext context, Content content, string type)
    {
        if (!_snapshots.TryGetValue(content, out var snapshot))
        {
            snapshot = new Snapshot(Source(context, content));
            _snapshots[content] = snapshot;
        }
        if (!snapshot.Counts.TryGetValue(type, out var count))
            snapshot.Counts[type] = count = NativeWordCount.Count(snapshot.Markup, type, context.Options.Preview);
        return count;
    }

    private static string Source(BlockRenderContext context, Content content)
    {
        var body = content.Body;
        var suffix = "";
        if (!context.Options.Preview)
        {
            var gate = context.Services.GetService<IContentPasswordGate>();
            if (content.IsProtected && (gate is null || gate.IsLocked(content)))
                return gate?.PasswordForm(content).Value ?? "";
            var request = context.Services.GetService<IRequestContext>();
            var singular = request is null || request.IsSingular && request.Content?.Id == content.Id;
            var page = singular ? request?.Page ?? 1 : 1;
            body = BlockContentPagination.GetPage(body, page);
            var more = body.Blocks.ToList().FindIndex(static block => block.Type == "core/more");
            if (more >= 0)
            {
                var boundary = body.Blocks[more];
                if (!singular)
                {
                    body.Blocks = body.Blocks.Take(more).ToArray();
                    var label = boundary.GetString("customText");
                    suffix = " <a>" + Html.Escape(string.IsNullOrEmpty(label) ? PostData.Translator(context.Services)[NetPress.Localization.I18n.Mark("ContentBoundary.ReadMore")].Value : label) + "</a>";
                }
                else if (page <= 1 && content.Body.Blocks.Any(static block => block.Type == "core/more" && block.GetBoolean("noTeaser")))
                {
                    body.Blocks = body.Blocks.Skip(more).ToArray();
                }
            }
        }
        var registry = context.Services.GetService<IBlockRegistry>() ?? CoreBlocks.Default;
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        return AuthoredBodyMarkup.For(body, registry, sanitizer) + suffix;
    }

    private sealed class Snapshot(string markup)
    {
        internal string Markup { get; } = markup;
        internal Dictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);
    }
}
