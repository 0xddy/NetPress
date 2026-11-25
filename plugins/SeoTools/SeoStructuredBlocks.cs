using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Routing;
using NetPress.Sites;

namespace NetPress.Plugins.SeoTools;

/// <summary>结构化正文区块。页面可见文案和 Schema 共用属性读取逻辑。</summary>
internal static class SeoStructuredBlocks
{
    public const string Faq = "seo-tools/faq";
    public const string HowTo = "seo-tools/how-to";
    public const string Breadcrumbs = "seo-tools/breadcrumbs";
    private const int MaximumMinutes = 525600;

    public static void Configure(IShellBuilder shell)
    {
        const string publicStyles = "seo-tools-blocks.css";
        shell.Assets.Style(publicStyles, "wwwroot/blocks.css");
        shell.Blocks.Add(Faq, block => block.Title("FAQ").Description("Publish a list of questions and answers.")
            .Category(BlockCategories.Widgets).Icon("help")
            .Attribute(BlockAttributeDefinition.List("items", BlockAttributeType.Record))
            .Content(BlockContent.None).Supports(new BlockSupports { Anchor = true })
            .Assets(publicStyles).Editor("blocks.js", "blocks.css").RenderWith<SeoStructuredBlockRenderer>());
        shell.Blocks.Add(HowTo, block => block.Title("How-to").Description("Explain a task in ordered steps.")
            .Category(BlockCategories.Widgets).Icon("list-ordered")
            .Attribute(BlockAttributeDefinition.Text("heading", "Guide title", maxLength: 200))
            .Attribute(BlockAttributeDefinition.Text("description", "Guide description", maxLength: 4000))
            .Attribute(BlockAttributeDefinition.WholeNumber("estimatedMinutes", "Estimated time (minutes)", min: 1, max: MaximumMinutes))
            .Attribute(BlockAttributeDefinition.List("items", BlockAttributeType.Record))
            .Content(BlockContent.None).Supports(new BlockSupports { Anchor = true, Multiple = false })
            .Assets(publicStyles).Editor("blocks.js", "blocks.css").RenderWith<SeoStructuredBlockRenderer>());
        shell.Blocks.Add(Breadcrumbs, block => block.Title("Breadcrumbs").Description("Show the current page's location in the site hierarchy.")
            .Category(BlockCategories.Theme).Icon("chevron-right").Content(BlockContent.None)
            .Assets(publicStyles).Editor("blocks.js", "blocks.css").RenderWith<SeoStructuredBlockRenderer>());
    }

    public static StructuredContent Read(BlockTree tree)
    {
        var faq = new List<Entry>();
        var steps = new List<Entry>();
        string? heading = null;
        string? description = null;
        int? minutes = null;
        var remaining = new Stack<Block>(tree.Blocks.Reverse());
        while (remaining.TryPop(out var block))
        {
            if (block.Visibility is { ValueKind: JsonValueKind.False } || block.NeedsReview)
                continue;
            foreach (var child in block.Children.Reverse())
                remaining.Push(child);

            if (block.Type == Faq && faq.Count < 100)
            {
                faq.AddRange(Items(block).Take(100 - faq.Count));
            }
            else if (block.Type == HowTo && steps.Count == 0)
            {
                heading = SeoText.Plain(block.GetString("heading"));
                description = Description(block);
                minutes = EstimatedMinutes(block);
                steps.AddRange(Items(block));
            }
        }
        return new StructuredContent(faq, steps, heading) { HowToDescription = description, EstimatedMinutes = minutes };
    }

    internal static IEnumerable<Entry> Items(Block block)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attributes || !attributes.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var item in items.EnumerateArray().Take(50))
        {
            if (item.ValueKind == JsonValueKind.Object && Text(item, "title", 200) is { } title && Text(item, "text", 4000) is { } body)
            {
                yield return block.Type == HowTo
                    ? new Entry(title, body, Value(item, "image", 2048), Text(item, "imageAlt", 400))
                    : new Entry(title, body);
            }
        }

        static string? Text(JsonElement item, string name, int maximum) => SeoText.Plain(Value(item, name, maximum));
        static string? Value(JsonElement item, string name, int maximum) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text && text.Length <= maximum ? text : null;
    }

    internal static string? Description(Block block) => block.GetString("description") is { Length: <= 4000 } description ? SeoText.Plain(description) : null;

    internal static int? EstimatedMinutes(Block block)
    {
        var minutes = block.GetInt32("estimatedMinutes");
        return minutes is > 0 and <= MaximumMinutes ? minutes : null;
    }

    internal static string IsoDuration(int minutes) => XmlConvert.ToString(TimeSpan.FromMinutes(minutes));

    internal sealed record Entry(string Title, string Text, string? Image = null, string? ImageAlt = null)
    {
        public string? ImageUrl(SiteInfo site) => SeoText.Url(site, Image);

        public string AlternativeText => ImageAlt ?? Title;
    }

    internal sealed record StructuredContent(IReadOnlyList<Entry> Faq, IReadOnlyList<Entry> Steps, string? HowToTitle)
    {
        public static readonly StructuredContent Empty = new([], [], null);
        public string? HowToDescription { get; init; }
        public int? EstimatedMinutes { get; init; }
    }
}

internal sealed class SeoStructuredBlockRenderer : BlockRenderer
{
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        if (context.Block.Type == SeoStructuredBlocks.Breadcrumbs)
        {
            var request = context.Services.GetRequiredService<IRequestContext>();
            var trail = await context.Services.GetRequiredService<SeoBreadcrumbs>().RenderAsync(request, context.CancellationToken, context.Wrapper("np-seo-breadcrumbs"));
            return new Html(trail);
        }

        var items = SeoStructuredBlocks.Items(context.Block).ToArray();
        if (items.Length == 0)
            return Html.Empty;
        var isFaq = context.Block.Type == SeoStructuredBlocks.Faq;
        var html = new StringBuilder("<div").Append(context.Wrapper(isFaq ? "np-seo-faq" : "np-seo-howto")).Append('>');
        if (isFaq)
        {
            foreach (var item in items)
                html.Append("<details><summary>").Append(Html.Escape(item.Title)).Append("</summary><p>").Append(Html.Escape(item.Text)).Append("</p></details>");
        }
        else
        {
            var site = context.Services.GetRequiredService<ISiteInfo>().Current.ForPublic();
            if (SeoText.Plain(context.Block.GetString("heading")) is { } title)
                html.Append("<h2>").Append(Html.Escape(title)).Append("</h2>");
            if (SeoStructuredBlocks.EstimatedMinutes(context.Block) is { } minutes)
            {
                var translator = context.Services.GetRequiredService<IStringLocalizerFactory>().Create(SeoToolsPlugin.Id, "");
                html.Append("<p><time datetime=\"").Append(SeoStructuredBlocks.IsoDuration(minutes)).Append("\">")
                    .Append(Html.Escape(translator["Estimated time: {0} min", minutes].Value)).Append("</time></p>");
            }
            if (SeoStructuredBlocks.Description(context.Block) is { } description)
                html.Append("<p>").Append(Html.Escape(description)).Append("</p>");
            html.Append("<ol>");
            foreach (var item in items)
            {
                html.Append("<li><h3>").Append(Html.Escape(item.Title)).Append("</h3><p>").Append(Html.Escape(item.Text)).Append("</p>");
                if (item.ImageUrl(site) is { } image)
                {
                    html.Append("<img class=\"np-seo-howto-image\" src=\"").Append(Html.Escape(image)).Append("\" alt=\"")
                        .Append(Html.Escape(item.AlternativeText)).Append("\" loading=\"lazy\" decoding=\"async\">");
                }
                html.Append("</li>");
            }
            html.Append("</ol>");
        }
        return new Html(html.Append("</div>").ToString());
    }
}
