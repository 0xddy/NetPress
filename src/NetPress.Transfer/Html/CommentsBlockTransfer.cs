using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>评论模板只迁移作者配置与子区块，不写出当前查询的评论或身份操作。</summary>
internal static class CommentsBlockTransfer
{
    internal static bool Matches(string type) => type is "core/comments" or "core/post-comments" or "core/comment-template" or "core/comments-title"
        or "core/comment-author-name" or "core/comment-date" or "core/comment-content" or "core/comment-edit-link" or "core/comment-reply-link"
        or "core/comments-pagination" or "core/comments-pagination-previous" or "core/comments-pagination-numbers" or "core/comments-pagination-next" or "core/latest-comments";

    internal static bool Container(Block block) => block.Type is "core/comment-template" or "core/comments-pagination" || block.Type == "core/comments" && !block.GetBoolean("legacy");

    internal static JsonObject Import(string type, JsonObject? source)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false, regularAlign: true);
        if (type == "core/post-comments")
            attrs["legacy"] = true;
        if (type == "core/comment-date" && source?["format"] is { } format)
        {
            // 原生格式是 PHP token，不能沿历史 .NET format 字段解释。
            attrs["wpDateFormat"] = format.DeepClone();
            attrs.Remove("format");
        }
        if (type == "core/latest-comments")
        {
            if (source?["displayContent"] is null && source?["displayExcerpt"] is JsonValue old && old.TryGetValue<bool>(out var excerpt))
                attrs["displayContent"] = excerpt ? "excerpt" : "none";
            attrs.Remove("displayExcerpt");
        }
        if (type == "core/comments-pagination" && source?["layout"] is JsonObject layout)
        {
            foreach (var key in new[] { "orientation", "justifyContent", "flexWrap" })
            {
                if (layout[key] is { } value)
                    attrs[key] = value.DeepClone();
            }
        }
        return attrs;
    }

    internal static (string Attributes, string Html) Export(Block block, string children)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        if (block.Type == "core/comment-date")
        {
            attrs.Remove("wpDateFormat");
            attrs.Remove("format");
            if (PostDateTransfer.ExportFormat(block) is { } format)
                attrs["format"] = format;
        }
        if (block.Type == "core/latest-comments")
        {
            if (attrs["displayContent"] is null && attrs["displayExcerpt"] is JsonValue old && old.TryGetValue<bool>(out var excerpt))
                attrs["displayContent"] = excerpt ? "excerpt" : "none";
            attrs.Remove("displayExcerpt");
        }
        if (block.Type == "core/comments-pagination")
        {
            var layout = attrs["layout"] as JsonObject ?? new JsonObject { ["type"] = "flex" };
            foreach (var key in new[] { "orientation", "justifyContent", "flexWrap" })
            {
                if (attrs[key] is { } value)
                    layout[key] = value.DeepClone();
                attrs.Remove(key);
            }
            attrs["layout"] = layout;
        }
        if (block.Type != "core/comments" || !Container(block))
            return (attrs.ToJsonString(), Container(block) ? children : "");
        var common = TextBlockTransfer.Export(new Block { Type = "core/group", Attrs = block.Attrs }, groupContent: children, preserveGroupTypography: true);
        using var document = new HtmlParser().ParseDocument(common.Html);
        var wrapper = document.Body!.FirstElementChild!;
        var tag = block.GetString("tagName") is ("section" or "aside") and var requested ? requested : "div";
        var element = document.CreateElement(tag);
        foreach (var attribute in wrapper.Attributes)
            element.SetAttribute(attribute.Name, attribute.Value);
        element.ClassList.Remove("wp-block-group");
        element.ClassList.Add("wp-block-comments");
        element.InnerHtml = children;
        return (attrs.ToJsonString(), element.OuterHtml);
    }
}
