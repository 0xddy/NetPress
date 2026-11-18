using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Routing;

namespace NetPress.Plugins.SeoTools;

/// <summary>结构化正文区块。页面可见文案和 Schema 共用属性读取逻辑。</summary>
internal static class SeoStructuredBlocks
{
    public const string Faq = "seo-tools/faq";
    public const string HowTo = "seo-tools/how-to";
    public const string Breadcrumbs = "seo-tools/breadcrumbs";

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
                steps.AddRange(Items(block));
            }
        }
        return new StructuredContent(faq, steps, heading);
    }

    internal static IEnumerable<Entry> Items(Block block)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attributes || !attributes.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var item in items.EnumerateArray().Take(50))
        {
            if (item.ValueKind == JsonValueKind.Object && Text(item, "title", 200) is { } title && Text(item, "text", 4000) is { } body)
                yield return new Entry(title, body);
        }

        static string? Text(JsonElement item, string name, int maximum) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text && text.Length <= maximum ? SeoText.Plain(text) : null;
    }

    internal sealed record Entry(string Title, string Text);

    internal sealed record StructuredContent(IReadOnlyList<Entry> Faq, IReadOnlyList<Entry> Steps, string? HowToTitle)
    {
        public static readonly StructuredContent Empty = new([], [], null);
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
            if (SeoText.Plain(context.Block.GetString("heading")) is { } title)
                html.Append("<h2>").Append(Html.Escape(title)).Append("</h2>");
            html.Append("<ol>");
            foreach (var item in items)
                html.Append("<li><h3>").Append(Html.Escape(item.Title)).Append("</h3><p>").Append(Html.Escape(item.Text)).Append("</p></li>");
            html.Append("</ol>");
        }
        return new Html(html.Append("</div>").ToString());
    }
}
