using System.Text.Json;
using NetPress.Localization;

namespace NetPress.Blocks;

internal static partial class CoreBlocks
{
    private static void Comments(IBlockRegistry registry)
    {
        registry.AddCore("core/comments", b => b
            .Title(I18n.Mark("CommentsBlock.Title")).Description(I18n.Mark("CommentsBlock.Description"))
            .Category(BlockCategories.Theme).Icon("post-comments")
            .Attribute(BlockAttributeDefinition.Text("tagName", defaultValue: "div"))
            .Attribute(BlockAttributeDefinition.Boolean("legacy"))
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true, Align = WideAligns })
            .UsesContext(BlockContextKeys.ContentId, BlockContextKeys.ContentType)
            .Content(BlockContent.Blocks()).RendersChildren().RenderWith<CommentsBlock>());
        registry.AddCore("core/comment-template", b => b
            .Title(I18n.Mark("CommentsBlock.Template")).Description(I18n.Mark("CommentsBlock.TemplateDescription"))
            .Category(BlockCategories.Theme).Icon("layout").Parent("core/comments")
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true, Align = AllAligns, TextColor = false, BackgroundColor = false })
            .UsesContext(BlockContextKeys.ContentId).Content(BlockContent.Blocks()).RendersChildren().RenderWith<CommentTemplateBlock>());
        registry.AddCore("core/comments-title", b => b
            .Title(I18n.Mark("CommentsBlock.Heading")).Description(I18n.Mark("CommentsBlock.HeadingDescription"))
            .Category(BlockCategories.Theme).Icon("title").Ancestor("core/comments")
            .Attribute(BlockAttributeDefinition.Boolean("showPostTitle", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showCommentsCount", defaultValue: true))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", defaultValue: 2, min: 0, max: 6))
            .Attribute(BlockAttributeDefinition.List("levelOptions", BlockAttributeType.WholeNumber) with { Default = JsonSerializer.SerializeToElement<int[]>([1, 2, 3, 4, 5, 6]) })
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns))
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true, Align = AllAligns })
            .Content(BlockContent.None).RenderWith<CommentPartBlock>());
        foreach (var (name, title, description) in new[]
        {
            ("comment-author-name", I18n.Mark("CommentsBlock.Author"), I18n.Mark("CommentsBlock.AuthorDescription")),
            ("comment-date", I18n.Mark("CommentsBlock.Date"), I18n.Mark("CommentsBlock.DateDescription")),
            ("comment-content", I18n.Mark("CommentsBlock.Content"), I18n.Mark("CommentsBlock.ContentDescription")),
            ("comment-edit-link", I18n.Mark("CommentsBlock.Edit"), I18n.Mark("CommentsBlock.EditDescription")),
            ("comment-reply-link", I18n.Mark("CommentsBlock.Reply"), I18n.Mark("CommentsBlock.ReplyDescription")),
        })
        {
            registry.AddCore("core/" + name, b =>
            {
                b.Title(title).Description(description).Category(BlockCategories.Theme).Icon(name == "comment-date" ? "post-date" : name)
                    .Ancestor("core/comment-template").UsesContext(BlockContextKeys.CommentId)
                    .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns))
                    .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
                    .Supports(Typography with { Anchor = true, TextColor = name is not ("comment-edit-link" or "comment-reply-link"), Margin = name == "comment-content" ? [] : Typography.Margin })
                    .Content(BlockContent.None).RenderWith<CommentPartBlock>();
                if (name is "comment-author-name" or "comment-date")
                    b.Attribute(BlockAttributeDefinition.Boolean("isLink", defaultValue: true));
                if (name is "comment-author-name" or "comment-edit-link")
                    b.Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"));
                if (name == "comment-date")
                {
                    b.Attribute(BlockAttributeDefinition.Text("format", defaultValue: null))
                        .Attribute(BlockAttributeDefinition.Text("wpDateFormat", defaultValue: null));
                }
            });
        }
        registry.AddCore("core/comments-pagination", b => b
            .Title(I18n.Mark("CommentsBlock.Pagination")).Description(I18n.Mark("CommentsBlock.PaginationDescription"))
            .Category(BlockCategories.Theme).Icon("query-pagination").Parent("core/comments")
            .Attribute(BlockAttributeDefinition.Text("paginationArrow", defaultValue: "none"))
            .Attribute(BlockAttributeDefinition.Enum("orientation", ["horizontal", "vertical"], defaultValue: "horizontal"))
            .Attribute(BlockAttributeDefinition.Enum("justifyContent", ["left", "center", "right", "space-between"], defaultValue: "left"))
            .Attribute(BlockAttributeDefinition.Boolean("flexWrap", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Record("elements")).CommentPaginationAppearance()
            .Supports(Typography with { Anchor = true, Align = AllAligns, Padding = false, Margin = [] })
            .Content(BlockContent.Blocks("core/comments-pagination-previous", "core/comments-pagination-numbers", "core/comments-pagination-next"))
            .RendersChildren().RenderWith<CommentsPaginationBlock>());
        foreach (var (name, title) in new[]
        {
            ("comments-pagination-previous", I18n.Mark("CommentsBlock.Previous")),
            ("comments-pagination-numbers", I18n.Mark("CommentsBlock.Numbers")),
            ("comments-pagination-next", I18n.Mark("CommentsBlock.Next")),
        })
        {
            registry.AddCore("core/" + name, b =>
            {
                b.Title(title).Category(BlockCategories.Theme).Icon(name.Replace("comments-", "query-", StringComparison.Ordinal))
                    .Parent("core/comments-pagination").UsesContext(BlockContextKeys.ContentId, "comments/paginationArrow")
                    .Attribute(BlockAttributeDefinition.Record("elements")).CommentPaginationAppearance()
                    .Supports(Typography with { Anchor = true, TextColor = false, Padding = name == "comments-pagination-numbers", Margin = name == "comments-pagination-numbers" ? Typography.Margin : [] })
                    .RenderWith<CommentPartBlock>();
                if (name == "comments-pagination-numbers")
                    b.Content(BlockContent.None);
                else
                    b.Attribute(BlockAttributeDefinition.RichText("label") with { Default = null }).Content(BlockContent.Inline("label"));
            });
        }
        registry.AddCore("core/latest-comments", b => b
            .Version(2).Migrate(static (attrs, _) =>
            {
                if (attrs["displayContent"] is null && attrs["displayExcerpt"] is System.Text.Json.Nodes.JsonValue old && old.TryGetValue<bool>(out var excerpt))
                    attrs["displayContent"] = excerpt ? "excerpt" : "none";
                attrs.Remove("displayExcerpt");
                return attrs;
            })
            .Title(I18n.Mark("LatestCommentsBlock.Title")).Description(I18n.Mark("LatestCommentsBlock.Description"))
            .Category(BlockCategories.Widgets).Icon("comment")
            .Attribute(BlockAttributeDefinition.WholeNumber("commentsToShow", defaultValue: 5, min: 1, max: 100))
            .Attribute(BlockAttributeDefinition.Boolean("displayAvatar", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("displayDate", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("displayContent", ["none", "excerpt", "full"], defaultValue: "excerpt"))
            .Attribute(BlockAttributeDefinition.Boolean("displayExcerpt") with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true, Align = AllAligns })
            .Content(BlockContent.None).RenderWith<LatestCommentsBlock>());
    }
    private static BlockDefinitionBuilder CommentPaginationAppearance(this BlockDefinitionBuilder builder) => builder
        .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
        .Attribute(BlockAttributeDefinition.Text("gradient", defaultValue: null))
        .Attribute(BlockAttributeDefinition.Text("customGradient", defaultValue: null));
}
