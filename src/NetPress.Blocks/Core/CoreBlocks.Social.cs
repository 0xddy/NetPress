using System.Text.Json;
using NetPress.Localization;

namespace NetPress.Blocks;

internal static partial class CoreBlocks
{
    private static readonly string[] SocialContext = ["openInNewTab", "showLabels", "iconColor", "iconColorValue", "iconBackgroundColor", "iconBackgroundColorValue"];

    private static void Social(IBlockRegistry registry)
    {
        registry.AddCore("core/social-links", b => b
            .Title(I18n.Mark("SocialLinks.Title")).Description(I18n.Mark("SocialLinks.Description"))
            .Category(BlockCategories.Widgets).Icon("share").Keywords(I18n.Mark("SocialLinks.LinksKeyword"))
            .Attribute(BlockAttributeDefinition.Text("iconColor", defaultValue: null, maxLength: 256))
            .Attribute(BlockAttributeDefinition.Text("customIconColor", defaultValue: null, maxLength: 256))
            .Attribute(BlockAttributeDefinition.Text("iconColorValue", defaultValue: null, maxLength: 256))
            .Attribute(BlockAttributeDefinition.Text("iconBackgroundColor", defaultValue: null, maxLength: 256))
            .Attribute(BlockAttributeDefinition.Text("customIconBackgroundColor", defaultValue: null, maxLength: 256))
            .Attribute(BlockAttributeDefinition.Text("iconBackgroundColorValue", defaultValue: null, maxLength: 256))
            .Attribute(BlockAttributeDefinition.Boolean("openInNewTab"))
            .Attribute(BlockAttributeDefinition.Boolean("showLabels"))
            .Attribute(BlockAttributeDefinition.Text("size", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Record("layout") with { Default = JsonSerializer.SerializeToElement(new { type = "flex" }) })
            .TextAppearance()
            .Supports(new BlockSupports { Anchor = true, Align = TextAligns, Layout = true, BlockGap = true, BackgroundColor = true, Padding = true, Margin = ["top", "bottom", "left", "right"] })
            .ProvidesContext(SocialContext).Content(BlockContent.Blocks("core/social-link")).RendersChildren().RenderWith<SocialLinksBlock>());
        registry.AddCore("core/social-link", b =>
        {
            b.Title(I18n.Mark("SocialLinks.IconTitle")).Description(I18n.Mark("SocialLinks.IconDescription"))
                .Category(BlockCategories.Widgets).Icon("social:chain").Parent("core/social-links")
                .Attribute(BlockAttributeDefinition.Text("url", defaultValue: null, maxLength: 8192))
                .Attribute(BlockAttributeDefinition.Text("service", defaultValue: null, maxLength: 64))
                .Attribute(BlockAttributeDefinition.Text("label", defaultValue: null, maxLength: 1024))
                .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: null, maxLength: 1024))
                .Supports(new BlockSupports { Anchor = true }).UsesContext(SocialContext)
                .Content(BlockContent.None).RenderWith<SocialLinkBlock>();
            foreach (var service in SocialServices.All.Where(item => item.Variation))
            {
                if (service.Name == "wordpress")
                    b.DefaultVariation(service.Name, service.TitleKey, new { service = service.Name }, "social:" + service.Name);
                else
                    b.Variation(service.Name, service.TitleKey, new { service = service.Name }, "social:" + service.Name);
            }
        });
    }
}
