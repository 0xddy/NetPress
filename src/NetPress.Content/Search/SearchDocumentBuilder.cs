using Microsoft.EntityFrameworkCore;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Search;

namespace NetPress.Contents.Search;

/// <summary>
/// <see cref="ISearchDocumentBuilder"/> 的核心实现：
/// 读取内容、关联术语与作者显示名，对受密码保护内容强制留空摘要与正文，最后经 <see cref="SearchHooks.Document"/> 允许插件扩展或排除。
/// </summary>
public sealed class SearchDocumentBuilder(
    NetPressDbContext db,
    IContentTypeRegistry types,
    ITaxonomyRegistry taxonomies,
    IHooks hooks) : ISearchDocumentBuilder
{
    /// <summary>判断内容状态是否进入全文索引（仅 <c>published</c> 与 <c>private</c>）。</summary>
    internal static bool IsIndexableStatus(string status) =>
        status is ContentStatus.Published or ContentStatus.Private;

    /// <summary>判断内容类型是否参与站点全文检索（已注册且公开）。</summary>
    internal bool IsIndexableType(string type) =>
        types.Find(type) is { IsPublic: true };

    /// <inheritdoc />
    public async Task<SearchDocument?> BuildByIdAsync(long contentId, CancellationToken cancellationToken = default)
    {
        if (contentId <= 0)
        {
            return null;
        }

        var batch = await BuildBatchAsync([contentId], cancellationToken);
        return batch.GetValueOrDefault(contentId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<long, SearchDocument>> BuildBatchAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);
        var distinctIds = contentIds.Where(static id => id > 0).Distinct().ToArray();
        if (distinctIds.Length == 0)
        {
            return new Dictionary<long, SearchDocument>();
        }

        var rows = await db.Contents.AsNoTracking()
            .Where(c => distinctIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        var eligible = rows.Where(r => IsIndexableStatus(r.Status) && IsIndexableType(r.Type)).ToList();
        if (eligible.Count == 0)
        {
            return new Dictionary<long, SearchDocument>();
        }

        var eligibleIds = eligible.Select(static r => r.Id).ToArray();
        var termLinks = await (
            from link in db.ContentTerms.AsNoTracking()
            join term in db.Terms.AsNoTracking() on link.TermId equals term.Id
            where eligibleIds.Contains(link.ContentId)
            select new { link.ContentId, Term = term })
            .ToListAsync(cancellationToken);

        var termsByContent = termLinks
            .GroupBy(static item => item.ContentId)
            .ToDictionary(
                static g => g.Key,
                static g => g.Select(static item => MapTerm(item.Term)).ToArray());

        var authorIds = eligible
            .Where(static r => r.AuthorId is > 0)
            .Select(static r => r.AuthorId!.Value)
            .Distinct()
            .ToArray();
        var authors = authorIds.Length == 0
            ? new Dictionary<long, string>()
            : await db.UserProfiles.AsNoTracking()
                .Where(p => authorIds.Contains(p.UserId) && p.DisplayName != null)
                .ToDictionaryAsync(static p => p.UserId, static p => p.DisplayName!, cancellationToken);

        var result = new Dictionary<long, SearchDocument>(eligible.Count);
        foreach (var row in eligible)
        {
            var terms = termsByContent.GetValueOrDefault(row.Id) ?? [];
            var termsByTaxonomy = terms
                .GroupBy(static t => t.Taxonomy, StringComparer.Ordinal)
                .ToDictionary(
                    static g => g.Key,
                    static g => (IReadOnlyList<long>)[.. g.Select(static t => t.Id)],
                    StringComparer.Ordinal);
            var content = ContentStore.Map(row, termsByTaxonomy);
            var authorName = row.AuthorId is { } aid && authors.TryGetValue(aid, out var name) ? name : null;
            var doc = await BuildCoreAsync(content, terms, authorName, cancellationToken);
            if (doc is not null)
            {
                result[row.Id] = doc;
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<SearchDocument?> BuildAsync(Content content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!IsIndexableStatus(content.Status) || !IsIndexableType(content.Type))
        {
            return null;
        }

        var termIds = content.Terms.Values.SelectMany(static ids => ids).Distinct().ToArray();
        var terms = termIds.Length == 0
            ? []
            : await LoadTermsAsync(termIds, cancellationToken);

        string? authorName = null;
        if (content.AuthorId is { } authorId and > 0)
        {
            authorName = await db.UserProfiles.AsNoTracking()
                .Where(p => p.UserId == authorId)
                .Select(static p => p.DisplayName)
                .FirstOrDefaultAsync(cancellationToken);
        }

        return await BuildCoreAsync(content, terms, authorName, cancellationToken);
    }

    private async Task<SearchDocument?> BuildCoreAsync(Content content, IReadOnlyList<Term> terms, string? authorName, CancellationToken cancellationToken)
    {
        // 仅索引已注册且显式公开的分类法术语名称，避免已停用私有分类法残留关联泄漏。
        var publicTerms = terms.Where(t => taxonomies.Find(t.Taxonomy)?.IsPublic == true).ToArray();

        // 受密码保护的内容严禁将摘要、正文、附加文本与自定义属性送入全文索引，防止任何引擎泄露密文内容。
        var isProtected = content.IsProtected;
        var excerpt = isProtected ? null : BlockTextExtractor.StripHtml(content.Excerpt);
        var body = isProtected ? "" : BlockTextExtractor.Extract(content.Body);

        var document = new SearchDocument
        {
            ContentId = content.Id,
            Type = content.Type,
            Status = content.Status,
            Locale = content.Locale,
            Slug = content.Slug,
            Title = content.Title,
            Excerpt = string.IsNullOrWhiteSpace(excerpt) ? null : excerpt,
            Body = body,
            AuthorId = content.AuthorId,
            AuthorName = string.IsNullOrWhiteSpace(authorName) ? null : authorName,
            TermNames = [.. publicTerms.Select(static t => t.Name).Where(static n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase)],
            TermIds = [.. terms.Select(static t => t.Id).Distinct()],
            IsProtected = isProtected,
            Sticky = content.Sticky,
            CreatedAt = content.CreatedAt,
            PublishedAt = content.PublishedAt,
            UpdatedAt = content.UpdatedAt,
            Version = content.Version,
        };

        var filtered = await hooks.ApplyAsync(SearchHooks.Document, document, new SearchDocumentArgs(content, terms), cancellationToken);
        if (filtered is null)
        {
            return document with { Excluded = true };
        }

        // 安全不变量兜底：即使钩子误填了受保护内容的正文、摘要、扩展文本或属性，也在构建边界强制清空。
        if (isProtected)
        {
            filtered = filtered with
            {
                IsProtected = true,
                Excerpt = null,
                Body = "",
                ExtraText = new Dictionary<string, string>(StringComparer.Ordinal),
                Attributes = new Dictionary<string, SearchFieldValue>(StringComparer.Ordinal),
            };
        }

        return filtered;
    }

    private async Task<IReadOnlyList<Term>> LoadTermsAsync(long[] termIds, CancellationToken cancellationToken)
    {
        var rows = await db.Terms.AsNoTracking()
            .Where(t => termIds.Contains(t.Id))
            .ToListAsync(cancellationToken);
        return rows.Select(MapTerm).ToArray();
    }

    private static Term MapTerm(Data.Entities.TermRecord row) => new()
    {
        Id = row.Id,
        Uid = row.Uid,
        Taxonomy = row.Taxonomy,
        Name = row.Name,
        Slug = row.Slug,
        Description = row.Description,
        ParentId = row.ParentId,
        Fields = ContentStore.DeserializeFields(row.Fields),
        Count = row.Count,
        CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
        UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)),
        Version = row.Version,
    };
}
