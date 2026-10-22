using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Routing;

namespace NetPress.Menus;

/// <summary><see cref="IMenuStore"/> 的 EF 实现，请求作用域。菜单项按树保存、整体替换；解析时内容项取固定链接、术语项取归档链接。</summary>
public sealed class MenuStore : IMenuStore
{
    private const string FallbackSlug = "menu";

    private readonly NetPressDbContext _db;
    private readonly ISlugGenerator _slugs;
    private readonly IContentStore _contents;
    private readonly ITermStore _terms;
    private readonly IPermalinkRouter _router;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="slugs">slug 生成器。</param>
    /// <param name="contents">内容存储。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="router">固定链接路由器。</param>
    public MenuStore(NetPressDbContext db, ISlugGenerator slugs, IContentStore contents, ITermStore terms, IPermalinkRouter router)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(slugs);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(router);
        _db = db;
        _slugs = slugs;
        _contents = contents;
        _terms = terms;
        _router = router;
    }

    /// <inheritdoc />
    public async Task<MenuSaveResult> SaveAsync(MenuDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        MenuRecord? row = null;
        if (draft.Id is { } id)
        {
            row = await _db.Menus.SingleOrDefaultAsync(m => m.Id == id, cancellationToken) ?? throw new ContentNotFoundException($"菜单 {id} 不存在");
            if (row.Version != draft.Version)
            {
                throw new ContentConflictException($"菜单 {id} 已被别人修改（草稿里的版本号 {draft.Version} 已过时），请重新读取后再改");
            }
        }

        var errors = new List<string>();
        var name = draft.Name.Trim();
        if (name.Length == 0)
        {
            errors.Add("菜单名字不能为空");
        }

        var slug = draft.Slug?.Trim();
        if (string.IsNullOrEmpty(slug))
        {
            slug = row?.Slug ?? _slugs.Generate(name);
            if (slug.Length == 0)
            {
                slug = FallbackSlug;
            }
        }

        if (!Slugs.IsValid(slug))
        {
            errors.Add($"slug「{slug}」不合法");
        }

        foreach (var location in draft.Locations)
        {
            if (!ContentTypeNames.IsValidSegment(location))
            {
                errors.Add($"位置名「{location}」不合法：小写字母开头，只能含小写字母、数字、连字符");
            }
        }

        ValidateItems(draft.Items, errors, depth: 0);
        if (errors.Count > 0)
        {
            return MenuSaveResult.Rejected(errors);
        }

        slug = await EnsureUniqueSlugAsync(slug!, draft.Id, cancellationToken);
        var locations = draft.Locations.Distinct(StringComparer.Ordinal).ToList();
        await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;

        // 一个位置只能挂一个菜单：别的菜单占着就摘下来
        if (locations.Count > 0)
        {
            var others = await _db.Menus.Where(m => draft.Id == null || m.Id != draft.Id).ToListAsync(cancellationToken);
            foreach (var other in others)
            {
                var current = DeserializeLocations(other.Locations);
                var remaining = current.Where(l => !locations.Contains(l, StringComparer.Ordinal)).ToList();
                if (remaining.Count != current.Count)
                {
                    other.Locations = SerializeLocations(remaining);
                }
            }
        }

        if (row is null)
        {
            row = new MenuRecord { Name = name, Slug = slug, Locations = SerializeLocations(locations) };
            _db.Menus.Add(row);
        }
        else
        {
            row.Name = name;
            row.Slug = slug;
            row.Locations = SerializeLocations(locations);
            _db.Entry(row).State = EntityState.Modified;   // 只改了菜单项时也要递增版本号
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            var menuId = row.Id;

            // 菜单项按 ID 对照更新：带着已有 ID 的更新、没有的新建、草稿里没出现的删掉——ID 稳定，后台与模板引用不会失效
            var existing = await _db.MenuItems.Where(i => i.MenuId == menuId).ToDictionaryAsync(static i => i.Id, cancellationToken);
            var kept = new HashSet<long>();
            await UpsertItemsAsync(menuId, null, draft.Items, existing, kept, cancellationToken);
            var stale = existing.Keys.Where(id => !kept.Contains(id)).ToList();
            if (stale.Count > 0)
            {
                foreach (var staleId in stale)
                {
                    _db.Entry(existing[staleId]).State = EntityState.Detached;
                }

                await _db.MenuItems.Where(i => stale.Contains(i.Id)).ExecuteDeleteAsync(cancellationToken);
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ContentConflictException($"菜单 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }

        foreach (var entry in _db.ChangeTracker.Entries<MenuItemRecord>().ToList())
        {
            entry.State = EntityState.Detached;
        }

        return MenuSaveResult.Saved((await GetAsync(row.Id, cancellationToken))!);
    }

    /// <inheritdoc />
    public async Task<Menu?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Menus.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        return row is null ? null : await MapAsync(row, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Menu?> FindAsync(string slug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        var row = await _db.Menus.AsNoTracking().SingleOrDefaultAsync(m => m.Slug == slug, cancellationToken);
        return row is null ? null : await MapAsync(row, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Menu>> AllAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _db.Menus.AsNoTracking().OrderBy(static m => m.Name).ThenBy(static m => m.Id).ToListAsync(cancellationToken);
        var result = new List<Menu>(rows.Count);
        foreach (var row in rows)
        {
            result.Add(await MapAsync(row, cancellationToken));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<Menu?> ForLocationAsync(string location, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(location);
        var rows = await _db.Menus.AsNoTracking().OrderBy(static m => m.Id).ToListAsync(cancellationToken);
        var row = rows.FirstOrDefault(m => DeserializeLocations(m.Locations).Contains(location, StringComparer.Ordinal));
        return row is null ? null : await MapAsync(row, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResolvedMenuItem>> ResolveAsync(string location, CancellationToken cancellationToken = default)
    {
        var menu = await ForLocationAsync(location, cancellationToken);
        if (menu is null || menu.Items.Count == 0)
        {
            return [];
        }

        var contentIds = menu.Items.Where(static i => i.Kind == MenuItemKinds.Content && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
        var termIds = menu.Items.Where(static i => i.Kind == MenuItemKinds.Term && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
        var contents = contentIds.Count == 0
            ? new Dictionary<long, Content>()
            : (await _contents.QueryAsync(new ContentQuery { Ids = contentIds, Statuses = [ContentStatus.Published], PageSize = Math.Min(contentIds.Count, ContentQuery.MaxPageSize) }, cancellationToken)).Items.ToDictionary(static c => c.Id);
        var terms = termIds.Count == 0
            ? new Dictionary<long, Term>()
            : (await _terms.QueryAsync(new TermQuery { Ids = termIds, PageSize = Math.Min(termIds.Count, TermQuery.MaxPageSize) }, cancellationToken)).Items.ToDictionary(static t => t.Id);
        var byParent = menu.Items.ToLookup(static i => i.ParentId);
        return Build(null);

        List<ResolvedMenuItem> Build(long? parentId)
        {
            var result = new List<ResolvedMenuItem>();
            foreach (var item in byParent[parentId].OrderBy(static i => i.SortOrder).ThenBy(static i => i.Id))
            {
                string label;
                string? url;
                switch (item.Kind)
                {
                    case MenuItemKinds.Content:
                        if (item.TargetId is not { } contentId || !contents.TryGetValue(contentId, out var content) || _router.PermalinkFor(content) is not { } permalink)
                        {
                            continue;   // 未发布、已删除或不公开的内容：整项连同子项不出现
                        }

                        label = item.Label.Length > 0 ? item.Label : content.Title;
                        url = permalink;
                        break;
                    case MenuItemKinds.Term:
                        if (item.TargetId is not { } termId || !terms.TryGetValue(termId, out var term) || _router.TermArchiveFor(term.Taxonomy, term.Slug) is not { } archive)
                        {
                            continue;
                        }

                        label = item.Label.Length > 0 ? item.Label : term.Name;
                        url = archive;
                        break;
                    case MenuItemKinds.Url:
                        label = item.Label;
                        url = item.Url;
                        break;
                    default:
                        label = item.Label;
                        url = null;
                        break;
                }

                result.Add(new ResolvedMenuItem(item, label, url, Build(item.Id)));
            }

            return result;
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Menus.SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (row is null)
        {
            return false;
        }

        _db.Menus.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static void ValidateItems(IReadOnlyList<MenuItemDraft> items, List<string> errors, int depth)
    {
        if (depth > 10)
        {
            errors.Add("菜单最多嵌套 10 层");
            return;
        }

        foreach (var item in items)
        {
            if (!MenuItemKinds.All.Contains(item.Kind, StringComparer.Ordinal))
            {
                errors.Add($"菜单项种类「{item.Kind}」未知");
                continue;
            }

            var label = item.Label?.Trim() ?? "";
            if (label.Length > 200)
            {
                errors.Add($"菜单项标签「{label[..20]}…」最长 200 个字符");
            }

            switch (item.Kind)
            {
                case MenuItemKinds.Content or MenuItemKinds.Term when item.TargetId is null or <= 0:
                    errors.Add($"{(item.Kind == MenuItemKinds.Content ? "内容" : "术语")}菜单项要给目标 ID");
                    break;
                case MenuItemKinds.Url:
                    if (label.Length == 0)
                    {
                        errors.Add("链接菜单项要有标签");
                    }

                    if (string.IsNullOrWhiteSpace(item.Url) || !IsSafeUrl(item.Url))
                    {
                        errors.Add($"链接菜单项「{label}」的地址不合法：要是站内路径或 http(s) / mailto / tel 地址");
                    }

                    break;
                case MenuItemKinds.Custom when label.Length == 0:
                    errors.Add("自定义菜单项要有标签");
                    break;
                default:
                    break;
            }

            ValidateItems(item.Children, errors, depth + 1);
        }
    }

    private static bool IsSafeUrl(string url)
    {
        var trimmed = url.Trim();
        if (trimmed.StartsWith('/') || trimmed.StartsWith('#'))
        {
            return !trimmed.StartsWith("//", StringComparison.Ordinal);
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "tel";
    }

    private async Task UpsertItemsAsync(long menuId, long? parentId, IReadOnlyList<MenuItemDraft> items, Dictionary<long, MenuItemRecord> existing, HashSet<long> kept, CancellationToken cancellationToken)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            MenuItemRecord row;
            if (item.Id is { } id && existing.TryGetValue(id, out var found) && !kept.Contains(id))
            {
                row = found;
                kept.Add(id);
            }
            else
            {
                row = new MenuItemRecord { MenuId = menuId, Kind = item.Kind, Label = "", Fields = "{}" };
                _db.MenuItems.Add(row);
            }

            row.ParentId = parentId;
            row.SortOrder = i;
            row.Kind = item.Kind;
            row.TargetId = item.Kind is MenuItemKinds.Content or MenuItemKinds.Term ? item.TargetId : null;
            row.Url = item.Kind == MenuItemKinds.Url ? item.Url!.Trim() : null;
            row.Label = item.Label?.Trim() ?? "";
            row.Fields = SerializeFields(item.Fields);
            await _db.SaveChangesAsync(cancellationToken);
            if (item.Children.Count > 0)
            {
                await UpsertItemsAsync(menuId, row.Id, item.Children, existing, kept, cancellationToken);
            }
        }
    }

    private async Task<Menu> MapAsync(MenuRecord row, CancellationToken cancellationToken)
    {
        var menuId = row.Id;
        var items = await _db.MenuItems.AsNoTracking().Where(i => i.MenuId == menuId).OrderBy(static i => i.ParentId).ThenBy(static i => i.SortOrder).ThenBy(static i => i.Id).ToListAsync(cancellationToken);
        return new Menu
        {
            Id = row.Id,
            Name = row.Name,
            Slug = row.Slug,
            Locations = DeserializeLocations(row.Locations),
            Items = [.. items.Select(static i => new MenuItem
            {
                Id = i.Id,
                MenuId = i.MenuId,
                ParentId = i.ParentId,
                SortOrder = i.SortOrder,
                Kind = i.Kind,
                TargetId = i.TargetId,
                Url = i.Url,
                Label = i.Label,
                Fields = DeserializeFields(i.Fields),
            })],
            CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
            UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)),
            Version = row.Version,
        };
    }

    private static string SerializeLocations(IReadOnlyList<string> locations) => JsonSerializer.Serialize(locations.ToArray(), FieldJsonContext.Default.StringArray);

    private static List<string> DeserializeLocations(string json) =>
        string.IsNullOrWhiteSpace(json) ? [] : [.. JsonSerializer.Deserialize(json, FieldJsonContext.Default.StringArray) ?? []];

    private static string SerializeFields(IReadOnlyDictionary<string, JsonElement> fields) =>
        fields.Count == 0 ? "{}" : JsonSerializer.Serialize(new Dictionary<string, JsonElement>(fields), BlockTreeJsonContext.Default.DictionaryStringJsonElement);

    private static Dictionary<string, JsonElement> DeserializeFields(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private async Task<string> EnsureUniqueSlugAsync(string slug, long? excludeId, CancellationToken cancellationToken)
    {
        var baseSlug = slug.Length > Slugs.MaxLength - 4 ? slug[..(Slugs.MaxLength - 4)] : slug;
        var prefix = baseSlug + "-";
        var taken = await _db.Menus.AsNoTracking()
            .Where(m => (m.Slug == baseSlug || m.Slug.StartsWith(prefix)) && (excludeId == null || m.Id != excludeId))
            .Select(static m => m.Slug)
            .ToListAsync(cancellationToken);
        if (taken.Count == 0 || !taken.Contains(slug, StringComparer.Ordinal))
        {
            return slug;
        }

        var used = new HashSet<string>(taken, StringComparer.Ordinal);
        for (var i = 2; ; i++)
        {
            var candidate = prefix + i.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
