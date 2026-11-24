using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Media;

/// <summary>按需分批检查现存内容，每页额外查找一条可见引用以确定是否可以继续翻页。</summary>
internal sealed class MediaUsageQuery(NetPressDbContext db, IMediaLibrary library, IContentStore contents,
    IContentAuthorizer authorizer, IContentTypeRegistry types, IBlockRegistry blocks, ISiteInfo site, IFileStoreResolver files) : IMediaUsageQuery
{
    public async Task<MediaUsagePage> FindAsync(long mediaId, ClaimsPrincipal user, long after = 0, int limit = 20, CancellationToken cancellationToken = default)
    {
        if (user.Identity?.IsAuthenticated != true || await contents.GetAsync(mediaId, cancellationToken) is not { Type: MediaContentType.Name } attachment ||
            !await authorizer.CanAsync(user, ContentOperation.Edit, attachment, cancellationToken) || await library.GetAsync(mediaId, cancellationToken) is not { } item)
        {
            return new([], null);
        }
        var urls = item.Variants.Keys.Select(size => library.UrlFor(item, size)).Append(item.Url);
        if (item.OriginalPath is { } original)
            urls = urls.Append(files.GetRequired(item.Storage).PublicUrl(original));
        var matcher = new MediaReferenceMatcher(mediaId, new Uri(site.Current.Url), urls, blocks);
        var results = new List<MediaContentUsage>();
        var emptyBody = BlockTree.Empty.ToJson();
        var cursor = Math.Max(after, 0);
        limit = Math.Clamp(limit, 1, 100);
        var isMySql = db.Database.ProviderName == PluginColumnTypes.MySqlProvider;
        const int batch = 64;
        while (true)
        {
            var ids = await db.Contents.AsNoTracking().Where(row => row.Id > cursor && row.Type != MediaContentType.Name &&
                (row.FeaturedMediaId == mediaId ||
                    (isMySql
                        ? ContentSearchFunctions.JsonLength(row.Fields) > 0 || ContentSearchFunctions.JsonLengthAt(row.Body, "$.blocks") > 0
                        : row.Fields != "{}" || row.Body != emptyBody)))
                .OrderBy(row => row.Id).Select(row => row.Id).Take(batch).ToArrayAsync(cancellationToken);
            if (ids.Length == 0)
                break;
            var page = await contents.QueryAsync(new ContentQuery { Ids = ids, PageSize = ids.Length, NoCache = true }, cancellationToken);
            foreach (var content in page.Items.OrderBy(row => row.Id))
            {
                if (types.Find(content.Type) is not { } type || !type.ShowInAdmin)
                    continue;
                var (fields, positions) = matcher.Find(content, type);
                var featured = content.FeaturedMediaId == mediaId;
                if (!(featured || fields.Count > 0 || positions.Count > 0) || !await authorizer.CanAsync(user, ContentOperation.Edit, content, cancellationToken))
                    continue;
                if (results.Count == limit)
                    return new(results, results[^1].Id);
                results.Add(new(content.Id, content.Type, content.Title, featured, fields, positions));
            }
            if (ids.Length < batch)
                break;
            cursor = ids[^1];
        }
        return new(results, null);
    }
}
