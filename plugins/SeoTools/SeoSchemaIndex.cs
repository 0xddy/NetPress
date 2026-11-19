using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Plugins.SeoTools;

/// <summary>按公开内容类型生成 Schema 索引与逐行 JSON 数据。</summary>
internal sealed class SeoSchemaIndex(IServiceProvider services, SiteInfo site, IPermalinkRouter router, SeoSettings settings,
    ReadingSettings reading, CancellationToken cancellationToken)
{
    internal const string IndexPath = "/schemamap.xml";
    internal const string DataPrefix = "/api/v1/seo/schema-aggregator/";
    private const string SchemaContentType = "structuredData/schema.org";
    private static readonly XNamespace Sitemap = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private static readonly XNamespace SchemaFeed = "http://schema.org/schemas/schemafeed/0.1";

    public static bool Handles(string path) => path == IndexPath || path.StartsWith(DataPrefix, StringComparison.Ordinal);

    public async Task<string> IndexAsync()
    {
        var index = new XElement(Sitemap + "urlset", new XAttribute(XNamespace.Xmlns + "sf", SchemaFeed));
        foreach (var type in services.GetRequiredService<IContentTypeRegistry>().All.Where(Includes)
            .OrderBy(static type => type.MenuOrder).ThenBy(static type => type.Name, StringComparer.Ordinal))
        {
            var size = PageSize(type.Name);
            var page = 1;
            var count = 0;
            var modified = DateTimeOffset.MinValue;
            await foreach (var content in EligibleAsync(type.Name))
            {
                if (content.UpdatedAt > modified)
                    modified = content.UpdatedAt;

                if (++count == size)
                {
                    AppendShard(index, type.Name, page++, modified);
                    count = 0;
                    modified = DateTimeOffset.MinValue;
                }
            }
            if (count > 0)
                AppendShard(index, type.Name, page, modified);
        }

        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + index + "\n";
    }

    public async Task<string?> DataAsync(string path)
    {
        var segments = path[DataPrefix.Length..].Split('/');
        var type = segments[0];
        var page = 1;
        if (segments.Length > 2 || (segments.Length == 2 &&
            (!int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1))
            || services.GetRequiredService<IContentTypeRegistry>().Find(type) is not { } definition || !Includes(definition))
        {
            return null;
        }

        var size = PageSize(type);
        var skip = (long)(page - 1) * size;
        var metadata = services.GetRequiredService<SeoMetadata>();
        var lines = new StringBuilder();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var content in EligibleAsync(type, skip + 1))
        {
            if (skip > 0)
            {
                skip--;
                continue;
            }

            if (await metadata.SchemaForContentAsync(content, settings, reading, site, cancellationToken) is { } nodes)
            {
                foreach (var node in nodes.OfType<JsonObject>())
                {
                    if (node["@id"]?.GetValue<string>() is not { } id || !ids.Add(id))
                        continue;

                    node.Insert(0, "@context", SeoGraph.ContextUrl);
                    lines.Append(node.ToJsonString()).Append('\n');
                }
            }
            if (--size == 0)
                break;
        }

        return lines.Length == 0 ? null : lines.ToString();
    }

    private bool Includes(ContentTypeDefinition type) => type.IsPublic && type.Permalink is not null
        && type.Name != MediaContentType.Name && settings.ForType(type.Name).Index;

    private async IAsyncEnumerable<Content> EligibleAsync(string type, long minimum = 1)
    {
        var store = services.GetRequiredService<IContentStore>();
        var query = ContentQuery.For(type).WithStatus(ContentStatus.Published).OrderBy(ContentOrder.PublishedAscending) with { NoCache = true };
        for (var batch = 1; ; batch++)
        {
            var current = await store.QueryAsync(query.Paged(batch, ContentQuery.MaxPageSize), cancellationToken);
            if (current.Items.Count == 0 || current.Total < minimum)
                yield break;

            foreach (var content in current.Items)
            {
                if (content.Type == type && SeoDiscovery.IndexableContentUrl(content, settings, reading, site, router) is not null)
                    yield return content;
            }

            if (!current.HasNext)
                yield break;
        }
    }

    private void AppendShard(XElement index, string type, int page, DateTimeOffset modified)
    {
        var path = DataPrefix + type + (page == 1 ? "" : "/" + page.ToString(CultureInfo.InvariantCulture));
        if (SeoText.Url(site, path) is not { } url)
            return;

        index.Add(new XElement(Sitemap + "url", new XAttribute("contentType", SchemaContentType),
            new XElement(Sitemap + "loc", url),
            new XElement(Sitemap + "lastmod", modified.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
            new XElement(Sitemap + "changefreq", "daily"),
            new XElement(Sitemap + "priority", "0.8"),
            new XElement(SchemaFeed + "contentType", SchemaContentType)));
    }

    private static int PageSize(string type) => type == "product" ? 100 : 1000;
}
