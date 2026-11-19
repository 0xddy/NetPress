using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>显式简码块保留原文和身份；公共注释只剥离序列化器加的一对框架换行。</summary>
internal static partial class ShortcodeTransfer
{
    internal static Block Import(JsonObject? source, string content, HtmlConvertOptions options)
    {
        if (content.Length >= 2 && content[0] == '\n' && content[^1] == '\n')
            content = content[1..^1];
        var attrs = ContextualBlockTransfer.Import(source, navigation: false);
        attrs["text"] = QuoteTransfer.Text(source, "text") ?? content;
        if (!options.DeferQueryContentReferences && (options.MapMediaId is not null || options.MapContentId is not null))
            attrs["text"] = References(QuoteTransfer.Text(attrs, "text") ?? "", options.MapMediaId, options.MapContentId, out _);
        var block = HtmlBlockConverter.Make("core/shortcode", attrs);
        if (attrs["metadata"] is JsonObject metadata)
            block.Name = QuoteTransfer.Text(metadata, "name");
        return block;
    }

    internal static string? Attributes(Block block)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        attrs.Remove("text");
        attrs.Remove("wpPendingShortcodeTargets");
        if (block.Name is { } name)
        {
            var metadata = attrs["metadata"] as JsonObject ?? new JsonObject();
            metadata["name"] = name;
            if (attrs["metadata"] is null)
                attrs["metadata"] = metadata;
        }
        if (block.IgnoredHookedBlocks is { } ignored)
        {
            var metadata = attrs["metadata"] as JsonObject ?? new JsonObject();
            metadata["ignoredHookedBlocks"] = new JsonArray(ignored.Select(static value => (JsonNode)JsonValue.Create(value)!).ToArray());
            if (attrs["metadata"] is null)
                attrs["metadata"] = metadata;
        }
        return attrs.Count == 0 ? null : attrs.ToJsonString();
    }

    /// <summary>只改已知图库/列表的引用数字，保留原有引号、空白和简码身份；转义和未知标签不参与。</summary>
    internal static string References(string text, Func<long, long?>? media, Func<long, long?>? contents, out bool pending)
    {
        try
        {
            return RewriteReferences(text, media, contents, out pending);
        }
        catch (RegexMatchTimeoutException)
        {
            // 不闭合的长原文仍保留简码身份；运行时的同类预算也不会执行这个无法完成匹配的输入。
            pending = false;
            return text;
        }
    }

    private static string RewriteReferences(string text, Func<long, long?>? media, Func<long, long?>? contents, out bool pending)
    {
        var missing = false;
        var rewritten = OpenTags().Replace(text, tag =>
        {
            var attributes = tag.Groups["attrs"];
            var replacement = Arguments().Replace(attributes.Value, attribute =>
            {
                var nameGroup = attribute.Groups[1].Success ? 1 : attribute.Groups[3].Success ? 3 : attribute.Groups[5].Success ? 5 : 0;
                if (nameGroup == 0)
                    return attribute.Value;
                var name = attribute.Groups[nameGroup].Value.ToLowerInvariant();
                var mapper = name is "ids" or "include" or "exclude" ? media : name == "id" ? contents : null;
                var value = attribute.Groups[nameGroup + 1];
                if (mapper is null || !IdList().IsMatch(value.Value) || name == "id" && value.Value.Contains(',', StringComparison.Ordinal))
                    return attribute.Value;
                var mapped = Digits().Replace(value.Value, number =>
                {
                    if (!long.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
                        return number.Value;
                    var target = mapper(id);
                    missing |= target is not > 0;
                    return (target is > 0 ? target.Value : 0).ToString(CultureInfo.InvariantCulture);
                });
                var offset = value.Index - attribute.Index;
                return attribute.Value[..offset] + mapped + attribute.Value[(offset + value.Length)..];
            });
            var start = attributes.Index - tag.Index;
            return tag.Value[..start] + replacement + tag.Value[(start + attributes.Length)..];
        });
        pending = missing;
        return rewritten;
    }

    [GeneratedRegex(@"(?<!\[)\[(?:gallery|playlist)(?![\w-])(?<attrs>[^\]\/]*(?:\/(?!\])[^\]\/]*)*?)(?:\/)?\]", RegexOptions.CultureInvariant, 250)]
    private static partial Regex OpenTags();
    [GeneratedRegex("([\\w-]+)\\s*=\\s*\"([^\"]*)\"(?:\\s|$)|([\\w-]+)\\s*=\\s*'([^']*)'(?:\\s|$)|([\\w-]+)\\s*=\\s*([^\\s'\"]+)(?:\\s|$)|\"([^\"]*)\"(?:\\s|$)|'([^']*)'(?:\\s|$)|(\\S+)(?:\\s|$)", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Arguments();
    [GeneratedRegex(@"\A\s*[0-9]+(?:\s*,\s*[0-9]+)*\s*\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex IdList();
    [GeneratedRegex("[0-9]+", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Digits();
}
