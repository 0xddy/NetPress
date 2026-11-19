using NetPress.Localization;

namespace NetPress.Blocks;

internal static partial class CoreBlocks
{
    private static void File(IBlockRegistry registry) => registry.AddCore("core/file", b => b
        .Title(I18n.Mark("FileBlock.Title")).Description(I18n.Mark("FileBlock.Description"))
        .Category(BlockCategories.Media).Icon("file")
        .Attribute(BlockAttributeDefinition.Media("media"))
        .Attribute(BlockAttributeDefinition.Url("href"))
        .Attribute(BlockAttributeDefinition.Text("fileId", defaultValue: null, maxLength: 256))
        .Attribute(BlockAttributeDefinition.RichText("fileName"))
        .Attribute(BlockAttributeDefinition.Url("textLinkHref"))
        .Attribute(BlockAttributeDefinition.Enum("textLinkTarget", ["_blank"]) with { Default = null })
        .Attribute(BlockAttributeDefinition.Boolean("showDownloadButton", defaultValue: true))
        .Attribute(BlockAttributeDefinition.RichText("downloadButtonText"))
        .Attribute(BlockAttributeDefinition.Boolean("displayPreview") with { Default = null })
        .Attribute(BlockAttributeDefinition.Number("previewHeight", defaultValue: 600, min: 0))
        .TextAppearance()
        .Supports(new BlockSupports
        {
            Anchor = true,
            Align = AllAligns,
            BackgroundColor = true,
            TextColor = false,
            Padding = true,
            Margin = ["top", "bottom", "left", "right"],
            ElementColors = ["link"],
        })
        .Content(BlockContent.None).RenderWith<FileBlock>());
}
