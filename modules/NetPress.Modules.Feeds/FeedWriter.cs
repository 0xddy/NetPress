using System.Globalization;
using System.Xml;

namespace NetPress.Modules.Feeds;

/// <summary>一个 feed 的数据。</summary>
/// <param name="Title">标题。</param>
/// <param name="Link">对应页面的绝对地址。</param>
/// <param name="SelfLink">feed 自己的绝对地址。</param>
/// <param name="Description">描述。</param>
/// <param name="Locale">语言。</param>
/// <param name="Updated">最近更新时间。</param>
/// <param name="Items">条目。</param>
internal sealed record FeedChannel(string Title, string Link, string SelfLink, string? Description, string Locale, DateTimeOffset Updated, IReadOnlyList<FeedItem> Items);

/// <summary>一条内容。</summary>
/// <param name="Title">标题。</param>
/// <param name="Link">绝对地址，未提供稳定标识时用作条目标识。</param>
/// <param name="Published">发布时间。</param>
/// <param name="Updated">更新时间。</param>
/// <param name="Author">作者名；没有为 <see langword="null"/>。</param>
/// <param name="Categories">术语名。</param>
/// <param name="Summary">摘要（纯文本）；没有为 <see langword="null"/>。</param>
/// <param name="ContentHtml">全文 HTML；没有为 <see langword="null"/>。</param>
internal sealed record FeedItem(string Title, string Link, DateTimeOffset Published, DateTimeOffset Updated, string? Author, IReadOnlyList<string> Categories, string? Summary, string? ContentHtml)
{
    internal bool SummaryIsHtml { get; init; }
    internal string? StableId { get; init; }
    internal FeedReply? ReplyTo { get; init; }
}

internal sealed record FeedReply(string Id, string Link);

/// <summary>把 feed 写成 RSS 2.0 或 Atom 1.0。</summary>
internal static class FeedWriter
{
    private const string AtomNamespace = "http://www.w3.org/2005/Atom";
    private const string ContentNamespace = "http://purl.org/rss/1.0/modules/content/";
    private const string DcNamespace = "http://purl.org/dc/elements/1.1/";
    private const string ThreadNamespace = "http://purl.org/syndication/thread/1.0";
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n";

    /// <summary>RSS 2.0（带 atom:link self、dc:creator、content:encoded）。</summary>
    /// <param name="channel">数据。</param>
    /// <returns>XML。</returns>
    public static string Rss(FeedChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        using (var xml = XmlWriter.Create(text, Settings()))
        {
            xml.WriteStartElement("rss");
            xml.WriteAttributeString("version", "2.0");
            xml.WriteAttributeString("xmlns", "atom", null, AtomNamespace);
            xml.WriteAttributeString("xmlns", "content", null, ContentNamespace);
            xml.WriteAttributeString("xmlns", "dc", null, DcNamespace);
            xml.WriteStartElement("channel");
            xml.WriteElementString("title", channel.Title);
            xml.WriteElementString("link", channel.Link);
            xml.WriteStartElement("link", AtomNamespace);
            xml.WriteAttributeString("href", channel.SelfLink);
            xml.WriteAttributeString("rel", "self");
            xml.WriteAttributeString("type", "application/rss+xml");
            xml.WriteEndElement();
            xml.WriteElementString("description", channel.Description ?? "");
            xml.WriteElementString("language", channel.Locale);
            xml.WriteElementString("lastBuildDate", Rfc1123(channel.Updated));
            xml.WriteElementString("generator", "NetPress");
            foreach (var item in channel.Items)
            {
                xml.WriteStartElement("item");
                xml.WriteElementString("title", item.Title);
                xml.WriteElementString("link", item.Link);
                var stableId = item.StableId is { Length: > 0 } id ? id : null;
                xml.WriteStartElement("guid");
                xml.WriteAttributeString("isPermaLink", stableId is null ? "true" : "false");
                xml.WriteString(stableId ?? item.Link);
                xml.WriteEndElement();
                xml.WriteElementString("pubDate", Rfc1123(item.Published));
                if (item.Author is not null)
                {
                    xml.WriteElementString("creator", DcNamespace, item.Author);
                }

                foreach (var category in item.Categories)
                {
                    xml.WriteElementString("category", category);
                }

                if (item.Summary is not null)
                {
                    xml.WriteElementString("description", item.Summary);
                }

                if (item.ContentHtml is not null)
                {
                    xml.WriteElementString("encoded", ContentNamespace, item.ContentHtml);
                }

                xml.WriteEndElement();
            }

            xml.WriteEndElement();
            xml.WriteEndElement();
        }

        return Declaration + text;
    }

    /// <summary>Atom 1.0。</summary>
    /// <param name="channel">数据。</param>
    /// <returns>XML。</returns>
    public static string Atom(FeedChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        using (var xml = XmlWriter.Create(text, Settings()))
        {
            xml.WriteStartElement("feed", AtomNamespace);
            xml.WriteAttributeString("xml", "lang", null, channel.Locale);
            xml.WriteElementString("id", AtomNamespace, channel.Link);
            xml.WriteElementString("title", AtomNamespace, channel.Title);
            if (channel.Description is { Length: > 0 } description)
            {
                xml.WriteElementString("subtitle", AtomNamespace, description);
            }

            xml.WriteElementString("updated", AtomNamespace, Rfc3339(channel.Updated));
            Link(xml, "alternate", channel.Link, "text/html");
            Link(xml, "self", channel.SelfLink, "application/atom+xml");
            xml.WriteElementString("generator", AtomNamespace, "NetPress");
            foreach (var item in channel.Items)
            {
                xml.WriteStartElement("entry", AtomNamespace);
                xml.WriteElementString("id", AtomNamespace, item.StableId ?? item.Link);
                xml.WriteElementString("title", AtomNamespace, item.Title);
                Link(xml, "alternate", item.Link, "text/html");
                if (item.ReplyTo is { } reply)
                {
                    xml.WriteStartElement("thr", "in-reply-to", ThreadNamespace);
                    xml.WriteAttributeString("ref", reply.Id);
                    xml.WriteAttributeString("href", reply.Link);
                    xml.WriteAttributeString("type", "text/html");
                    xml.WriteEndElement();
                }

                xml.WriteElementString("published", AtomNamespace, Rfc3339(item.Published));
                xml.WriteElementString("updated", AtomNamespace, Rfc3339(item.Updated));
                if (item.Author is not null)
                {
                    xml.WriteStartElement("author", AtomNamespace);
                    xml.WriteElementString("name", AtomNamespace, item.Author);
                    xml.WriteEndElement();
                }

                foreach (var category in item.Categories)
                {
                    xml.WriteStartElement("category", AtomNamespace);
                    xml.WriteAttributeString("term", category);
                    xml.WriteEndElement();
                }

                if (item.Summary is not null)
                {
                    xml.WriteStartElement("summary", AtomNamespace);
                    if (item.SummaryIsHtml)
                        xml.WriteAttributeString("type", "html");
                    xml.WriteString(item.Summary);
                    xml.WriteEndElement();
                }

                if (item.ContentHtml is not null)
                {
                    xml.WriteStartElement("content", AtomNamespace);
                    xml.WriteAttributeString("type", "html");
                    xml.WriteString(item.ContentHtml);
                    xml.WriteEndElement();
                }

                xml.WriteEndElement();
            }

            xml.WriteEndElement();
        }

        return Declaration + text;
    }

    private static void Link(XmlWriter xml, string rel, string href, string type)
    {
        xml.WriteStartElement("link", AtomNamespace);
        xml.WriteAttributeString("rel", rel);
        xml.WriteAttributeString("href", href);
        xml.WriteAttributeString("type", type);
        xml.WriteEndElement();
    }

    private static XmlWriterSettings Settings() => new() { Indent = true, OmitXmlDeclaration = true, NewLineChars = "\n" };

    private static string Rfc1123(DateTimeOffset value) => value.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);

    private static string Rfc3339(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
