using NetPress.Localization;

namespace NetPress.Blocks;

internal static partial class CoreBlocks
{
    private static void Rss(IBlockRegistry registry) => registry.AddCore("core/rss", b => b
        .Title(I18n.Mark("RssBlock.Title")).Description(I18n.Mark("RssBlock.Description"))
        .Category(BlockCategories.Widgets).Icon("rss")
        .Keywords(I18n.Mark("RssBlock.AtomKeyword"), I18n.Mark("RssBlock.FeedKeyword"))
        .Attribute(BlockAttributeDefinition.Text("feedURL", defaultValue: "", maxLength: 4096))
        .Attribute(BlockAttributeDefinition.Enum("blockLayout", ["list", "grid"], defaultValue: "list"))
        .Attribute(BlockAttributeDefinition.WholeNumber("columns", defaultValue: 2, min: 2, max: 6))
        .Attribute(BlockAttributeDefinition.WholeNumber("itemsToShow", defaultValue: 5, min: 1, max: 20))
        .Attribute(BlockAttributeDefinition.Boolean("displayExcerpt"))
        .Attribute(BlockAttributeDefinition.Boolean("displayAuthor"))
        .Attribute(BlockAttributeDefinition.Boolean("displayDate"))
        .Attribute(BlockAttributeDefinition.Boolean("openInNewTab"))
        .Attribute(BlockAttributeDefinition.WholeNumber("excerptLength", defaultValue: 55, min: 10, max: 100))
        .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: null, maxLength: 1024))
        .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
        .Supports(new BlockSupports { Anchor = true, Align = AllAligns, TextColor = true, BackgroundColor = true, Padding = true, Margin = ["top", "bottom", "left", "right"] })
        .Content(BlockContent.None).RenderWith<RssBlock>());
}
