using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>社交链接保留可编辑的服务与父子树，品牌链接由目标站点动态生成。</summary>
internal static class SocialLinksTransfer
{
    internal static bool Matches(string type) => type is "core/social-links" or "core/social-link";

    internal static JsonObject Import(JsonObject? attrs) => ContextualBlockTransfer.Import(attrs, navigation: false, regularAlign: true);

    internal static (string Attributes, string Html) Export(Block block, string children)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        if (block.Type == "core/social-link")
            return (attrs.ToJsonString(), "");
        var common = TextBlockTransfer.Export(new Block { Type = "core/group", Attrs = block.Attrs }, groupContent: children);
        // 动态配置出口会移除承载变体的生成类；静态 ul 的原生保存结构还需要同一 className。
        if (common.Attributes is { } appearance && JsonNode.Parse(appearance)?["className"] is { } classes)
            attrs["className"] = classes.DeepClone();
        using var document = new HtmlParser().ParseDocument(common.Html);
        var element = document.CreateElement("ul");
        foreach (var attribute in document.Body!.FirstElementChild!.Attributes)
            element.SetAttribute(attribute.Name, attribute.Value);
        element.ClassList.Remove("wp-block-group");
        element.ClassList.Add("wp-block-social-links");
        if (block.GetString("size") is ("has-small-icon-size" or "has-normal-icon-size" or "has-large-icon-size" or "has-huge-icon-size") and var size)
            element.ClassList.Add(size);
        if (block.GetBoolean("showLabels"))
            element.ClassList.Add("has-visible-labels");
        if (Set("iconColor") || Set("customIconColor") || Set("iconColorValue"))
            element.ClassList.Add("has-icon-color");
        if (Set("iconBackgroundColor") || Set("customIconBackgroundColor") || Set("iconBackgroundColorValue"))
            element.ClassList.Add("has-icon-background-color");
        element.InnerHtml = children;
        return (attrs.ToJsonString(), element.OuterHtml);

        bool Set(string name) => block.GetString(name) is { Length: > 0 };
    }
}
