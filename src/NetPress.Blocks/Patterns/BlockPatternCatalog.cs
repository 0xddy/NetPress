using System.Globalization;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;

namespace NetPress.Blocks.Patterns;

/// <summary>
/// <see cref="IBlockPatterns"/> 的实现（请求作用域）：注册表里的插件样板 → 各个 <see cref="IBlockPatternSource"/>（主题）→ 已发布、没有密码的用户样板（按标题）。
/// 没有注册样板内容类型（文章模块没启用）就没有用户样板。
/// </summary>
/// <param name="registry">样板注册表。</param>
/// <param name="sources">别的来源。</param>
/// <param name="types">内容类型注册表。</param>
/// <param name="store">内容存储；没有内容子系统时为 <see langword="null"/>。</param>
/// <param name="terms">术语存储；没有时为 <see langword="null"/>。</param>
/// <param name="factory">模块资源工厂。</param>
/// <param name="translator">翻译器；没接翻译子系统时为 <see langword="null"/>。</param>
internal sealed class BlockPatternCatalog(IBlockPatternRegistry registry, IEnumerable<IBlockPatternSource> sources, IContentTypeRegistry types, IContentStore? store = null, ITermStore? terms = null, IStringLocalizer? translator = null, IStringLocalizerFactory? factory = null) : IBlockPatterns
{
    /// <summary>一次最多列多少个用户样板。</summary>
    private const int UserLimit = ContentQuery.MaxPageSize;

    private readonly IStringLocalizer _translator = translator ?? I18n.Source;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<BlockPattern>> ListAsync(string? contentType = null, CancellationToken cancellationToken = default)
    {
        var result = registry.All.Where(static p => p.Inserter).Select(p => NavigationOverlayPatterns.Localize(p, _translator)).ToList();
        foreach (var source in sources)
        {
            result.AddRange((await source.GetPatternsAsync(cancellationToken).ConfigureAwait(false)).Where(static p => p.Inserter));
        }

        result.AddRange(await UserPatternsAsync(cancellationToken).ConfigureAwait(false));
        return contentType is { Length: > 0 }
            ? [.. result.Where(p => p.ContentTypes.Count == 0 || p.ContentTypes.Contains(contentType, StringComparer.Ordinal))]
            : result;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<BlockPatternCategory>> CategoriesAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<BlockPatternCategory>();
        foreach (var source in sources)
        {
            result.AddRange(await source.GetCategoriesAsync(cancellationToken).ConfigureAwait(false));
        }

        result.AddRange(registry.Categories.Select(category =>
        {
            var localizer = (factory ?? I18n.SourceFactory).Create(category.PluginId, string.Empty);
            return category with { Label = localizer[category.Label].Value, Description = category.Description is { } description ? localizer[description].Value : null };
        }));
        result = result.DistinctBy(static category => category.Name, StringComparer.Ordinal).ToList();
        if (terms is null || types.Find(PatternContent.Type) is null)
        {
            return result;
        }

        var page = await terms.QueryAsync(new TermQuery { Taxonomy = PatternContent.CategoryTaxonomy, PageSize = UserLimit }, cancellationToken).ConfigureAwait(false);
        foreach (var term in page.Items)
        {
            if (!result.Exists(c => c.Name == term.Slug))
            {
                result.Add(new BlockPatternCategory(term.Slug, term.Name, term.Description));
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<BlockPattern>> UserPatternsAsync(CancellationToken cancellationToken)
    {
        if (store is null || types.Find(PatternContent.Type) is null)
        {
            return [];
        }

        var page = await store.QueryAsync(ContentQuery.For(PatternContent.Type).WithStatus(ContentStatus.Published).OrderBy(ContentOrder.TitleAscending).Paged(1, UserLimit), cancellationToken).ConfigureAwait(false);
        var items = page.Items.Where(static c => string.IsNullOrEmpty(c.Password)).ToList();

        // 样板分类是术语 ID：一次查齐，换成 slug（与登记的分类名对得上）
        var slugs = new Dictionary<long, string>();
        var ids = items.SelectMany(static c => c.Terms.TryGetValue(PatternContent.CategoryTaxonomy, out var list) ? list : []).Distinct().ToList();
        if (ids.Count > 0 && terms is not null)
        {
            var found = await terms.QueryAsync(new TermQuery { Taxonomy = PatternContent.CategoryTaxonomy, Ids = ids, PageSize = ids.Count }, cancellationToken).ConfigureAwait(false);
            foreach (var term in found.Items)
            {
                slugs[term.Id] = term.Slug;
            }
        }

        return [.. items.Select(c => new BlockPattern
        {
            Name = PatternContent.UserNamespace + "/" + c.Id.ToString(CultureInfo.InvariantCulture),
            Title = string.IsNullOrWhiteSpace(c.Title) ? _translator["PublishPanel.NoTitle"].Value : c.Title,
            Description = string.IsNullOrWhiteSpace(c.Excerpt) ? null : c.Excerpt,
            Categories = c.Terms.TryGetValue(PatternContent.CategoryTaxonomy, out var list) ? [.. list.Where(slugs.ContainsKey).Select(id => slugs[id])] : [],
            Content = c.Body,
            Source = BlockPatternSource.User,
            ContentId = c.Id,
            Synced = PatternContent.IsSynced(c),
        })];
    }
}
