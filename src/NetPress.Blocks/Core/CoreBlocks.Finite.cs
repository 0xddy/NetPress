using NetPress.Localization;

namespace NetPress.Blocks;

internal static partial class CoreBlocks
{
    private static void Finite(IBlockRegistry registry)
    {
        registry.AddCore("core/details", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.Details")).Description(I18n.Mark("Finite.DetailsDescription")).Icon("details")
            .Attribute(BlockAttributeDefinition.RichText("summary"))
            .Attribute(BlockAttributeDefinition.Boolean("showContent"))
            .Attribute(BlockAttributeDefinition.Text("name"))
            .Attribute(BlockAttributeDefinition.Text("placeholder"))
            .Attribute(BlockAttributeDefinition.List("allowedBlocks", BlockAttributeType.Text) with { Default = null })
            .Content(BlockContent.TextBlocks("summary")).RenderWith<FiniteBlock>());
        registry.AddCore("core/accordion", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.Accordion")).Description(I18n.Mark("Finite.AccordionDescription")).Icon("accordion")
            .Attribute(BlockAttributeDefinition.Enum("iconPosition", ["left", "right"], defaultValue: "right"))
            .Attribute(BlockAttributeDefinition.Boolean("showIcon", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("autoclose"))
            .Attribute(BlockAttributeDefinition.WholeNumber("headingLevel", defaultValue: 3, min: 1, max: 6))
            .Attribute(BlockAttributeDefinition.List("levelOptions", BlockAttributeType.WholeNumber))
            .Attribute(BlockAttributeDefinition.Record("backgroundImage"))
            .Attribute(BlockAttributeDefinition.Text("backgroundSize", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Text("backgroundPosition", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Enum("backgroundRepeat", ["repeat", "no-repeat"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Enum("backgroundAttachment", ["scroll", "fixed"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("ariaLabel"))
            .Content(BlockContent.Blocks("core/accordion-item")).RendersChildren().RenderWith<FiniteBlock>());
        registry.AddCore("core/accordion-item", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.AccordionItem")).Description(I18n.Mark("Finite.AccordionItemDescription")).Icon("accordion")
            .Attribute(BlockAttributeDefinition.Boolean("openByDefault"))
            .Parent("core/accordion").Content(BlockContent.Blocks("core/accordion-heading", "core/accordion-panel"))
            .RendersChildren().RenderWith<FiniteBlock>());
        registry.AddCore("core/accordion-heading", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.AccordionHeading")).Description(I18n.Mark("Finite.AccordionHeadingDescription")).Icon("heading")
            .Supports(new BlockSupports { Visibility = false, Lock = false })
            .Attribute(BlockAttributeDefinition.RichText("title"))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", min: 1, max: 6))
            .Attribute(BlockAttributeDefinition.Boolean("openByDefault"))
            .Attribute(BlockAttributeDefinition.Enum("iconPosition", ["left", "right"], defaultValue: "right"))
            .Attribute(BlockAttributeDefinition.Boolean("showIcon", defaultValue: true))
            .UsesContext("core/accordion-icon-position", "core/accordion-show-icon", "core/accordion-heading-level", FiniteBlock.AccordionItemKey)
            .Parent("core/accordion-item").Content(BlockContent.Inline("title")).RenderWith<FiniteBlock>());
        registry.AddCore("core/accordion-panel", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.AccordionPanel")).Description(I18n.Mark("Finite.AccordionPanelDescription")).Icon("paragraph")
            .Supports(new BlockSupports { Visibility = false, Lock = false, TemplateLock = true })
            .Attribute(BlockAttributeDefinition.List("allowedBlocks", BlockAttributeType.Text) with { Default = null })
            .UsesContext("core/accordion-open-by-default", FiniteBlock.AccordionItemKey)
            .Parent("core/accordion-item").Content(BlockContent.Blocks()).RenderWith<FiniteBlock>());
        registry.AddCore("core/tabs", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.Tabs")).Description(I18n.Mark("Finite.TabsDescription")).Icon("tabs")
            .Attribute(BlockAttributeDefinition.WholeNumber("activeTabIndex", defaultValue: 0, min: 0))
            .Content(BlockContent.Blocks("core/tab-list", "core/tab-panels")).RendersChildren().RenderWith<FiniteBlock>());
        registry.AddCore("core/tab-list", b => FiniteAppearance(b, tabList: true)
            .Title(I18n.Mark("Finite.TabList")).Description(I18n.Mark("Finite.TabListDescription")).Icon("tabs")
            .Supports(new BlockSupports { Visibility = false, Lock = false })
            .Attribute(BlockAttributeDefinition.List("tabs", BlockAttributeType.Record))
            .Attribute(BlockAttributeDefinition.Text("ariaLabel"))
            .UsesContext(FiniteBlock.TabsKey).Parent("core/tabs").Content(BlockContent.None).RenderWith<FiniteBlock>());
        registry.AddCore("core/tab-panels", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.TabPanels")).Description(I18n.Mark("Finite.TabPanelsDescription")).Icon("paragraph")
            .Supports(new BlockSupports { Visibility = false, Lock = false })
            .UsesContext(FiniteBlock.TabsKey).Parent("core/tabs")
            .Content(BlockContent.Blocks("core/tab-panel")).RenderWith<FiniteBlock>());
        registry.AddCore("core/tab-panel", b => FiniteAppearance(b)
            .Title(I18n.Mark("Finite.TabPanel")).Description(I18n.Mark("Finite.TabPanelDescription")).Icon("paragraph")
            .Supports(new BlockSupports { Visibility = false })
            .Attribute(BlockAttributeDefinition.Text("label"))
            .UsesContext(FiniteBlock.TabsKey).Parent("core/tab-panels").Content(BlockContent.Blocks()).RenderWith<FiniteBlock>());
    }

    private static BlockDefinitionBuilder FiniteAppearance(BlockDefinitionBuilder builder, bool tabList = false) => builder
        .Category(BlockCategories.Design).TextAppearance().Attribute(BlockAttributeDefinition.Record("layout") with
        {
            Default = tabList ? System.Text.Json.JsonSerializer.SerializeToElement(new { type = "flex", flexWrap = "wrap" }) : null,
        });
}
