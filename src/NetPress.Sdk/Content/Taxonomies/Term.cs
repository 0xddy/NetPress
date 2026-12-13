using System.Text.Json;
using NetPress.Contents.Fields;
using NetPress.Hooks;

namespace NetPress.Contents.Taxonomies;

/// <summary>对某个术语的轻量引用。</summary>
/// <param name="Id">术语 ID。</param>
/// <param name="Taxonomy">分类法。</param>
public readonly record struct TermRef(long Id, string Taxonomy);

/// <summary>分类法里的一个值。不可变；修改走 <see cref="ToDraft"/> → <see cref="ITermStore.SaveAsync"/>。</summary>
public sealed record Term
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>对外引用用的 UUID v7。</summary>
    public required Guid Uid { get; init; }

    /// <summary>分类法。</summary>
    public required string Taxonomy { get; init; }

    /// <summary>名称。</summary>
    public required string Name { get; init; }

    /// <summary>slug，同一分类法内唯一。</summary>
    public required string Slug { get; init; }

    /// <summary>描述。</summary>
    public string? Description { get; init; }

    /// <summary>父术语 ID（分层分类法）。</summary>
    public long? ParentId { get; init; }

    /// <summary>字段值。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>挂着的已发布内容数。</summary>
    public int Count { get; init; }

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>最后更新时间。</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>乐观并发版本号。</summary>
    public required int Version { get; init; }

    /// <summary>引用。</summary>
    public TermRef Ref => new(Id, Taxonomy);

    /// <summary>按值比较。</summary>
    /// <param name="other">另一个术语。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(Term? other) =>
        other is not null
        && Id == other.Id && Uid == other.Uid && Taxonomy == other.Taxonomy && Name == other.Name && Slug == other.Slug && Description == other.Description
        && ParentId == other.ParentId && ContentFields.Equal(Fields, other.Fields) && Count == other.Count
        && CreatedAt == other.CreatedAt && UpdatedAt == other.UpdatedAt && Version == other.Version;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Uid, Taxonomy, Slug, Name, Version, ContentFields.Hash(Fields));

    /// <summary>转成草稿以便修改后保存。</summary>
    /// <returns>草稿。</returns>
    public TermDraft ToDraft() => new(Taxonomy)
    {
        Id = Id,
        Version = Version,
        Name = Name,
        Slug = Slug,
        Description = Description,
        ParentId = ParentId,
        Fields = Fields,
    };
}

/// <summary>要保存的术语。新术语 <see cref="Id"/> 为 <see langword="null"/>。</summary>
/// <param name="Taxonomy">分类法。</param>
public sealed record TermDraft(string Taxonomy)
{
    /// <summary>已有术语的 ID；新术语为 <see langword="null"/>。</summary>
    public long? Id { get; init; }

    /// <summary>读到的版本号，保存时做乐观并发检查。</summary>
    public int Version { get; init; }

    /// <summary>名称。</summary>
    public string Name { get; init; } = "";

    /// <summary>slug；为空时由名称生成并保证同一分类法内唯一。</summary>
    public string? Slug { get; init; }

    /// <summary>描述。</summary>
    public string? Description { get; init; }

    /// <summary>父术语 ID（分层分类法）。</summary>
    public long? ParentId { get; init; }

    /// <summary>字段值。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>是否新术语。</summary>
    public bool IsNew => Id is null;

    /// <summary>按值比较。</summary>
    /// <param name="other">另一份草稿。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(TermDraft? other) =>
        other is not null
        && Taxonomy == other.Taxonomy && Id == other.Id && Version == other.Version && Name == other.Name && Slug == other.Slug
        && Description == other.Description && ParentId == other.ParentId && ContentFields.Equal(Fields, other.Fields);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Taxonomy, Id, Version, Name, Slug, ContentFields.Hash(Fields));
}

/// <summary>术语排序。</summary>
public enum TermOrder
{
    /// <summary>名称正序。</summary>
    Name,

    /// <summary>内容数倒序，再按名称。</summary>
    CountDescending,

    /// <summary>名称倒序。</summary>
    NameDescending,

    /// <summary>内容数正序，再按名称。</summary>
    Count,

    /// <summary>slug 正序。</summary>
    Slug,

    /// <summary>slug 倒序。</summary>
    SlugDescending,

    /// <summary>描述正序（没有描述的在前），再按名称。</summary>
    Description,

    /// <summary>描述倒序，再按名称。</summary>
    DescriptionDescending,

    /// <summary>术语 ID 正序。</summary>
    Id,

    /// <summary>术语 ID 倒序。</summary>
    IdDescending,

    /// <summary>按 <see cref="TermQuery.Ids"/> 的首次出现顺序，先筛选有效项再分页。</summary>
    Include,
}

/// <summary>术语查询。不可变。</summary>
public sealed record TermQuery
{
    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 100;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 1000;

    /// <summary>分类法；<see langword="null"/> 不限。</summary>
    public string? Taxonomy { get; init; }

    /// <summary>父术语；<see langword="null"/> 不限（要只取顶层用 <see cref="TopLevel"/>）。</summary>
    public long? ParentId { get; init; }

    /// <summary>只取这个术语的全部后代，不包含它自身。</summary>
    public long? AncestorId { get; init; }

    /// <summary>只取顶层术语。</summary>
    public bool TopLevel { get; init; }

    /// <summary>只要这些 ID。</summary>
    public IReadOnlyList<long> Ids { get; init; } = [];

    /// <summary>只要这些 slug。</summary>
    public IReadOnlyList<string> Slugs { get; init; } = [];

    /// <summary>名称包含。</summary>
    public string? Search { get; init; }

    /// <summary>不要没有内容的术语。</summary>
    public bool HideEmpty { get; init; }

    /// <summary>隐藏空项时保留有非空后代的祖先，数量仍为该术语自己的内容数。</summary>
    public bool IncludeEmptyAncestors { get; init; }

    /// <summary>明确读取完整结果，忽略页码与每页上限；结果页码为 1。</summary>
    public bool Unpaged { get; init; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>排序。</summary>
    public TermOrder Order { get; init; } = TermOrder.Name;

    /// <summary>按可查询字段过滤（全部满足）。必须指定已注册的 <see cref="Taxonomy"/>。</summary>
    public IReadOnlyList<FieldFilter> FieldFilters { get; init; } = [];

    /// <summary>按可查询字段排序；多值取最小值，升降序均缺失值排在末尾，同值按术语 ID 升序。不能与 <see cref="TermOrder.Include"/> 同时使用。</summary>
    public FieldOrder? OrderByField { get; init; }

    /// <summary>某个分类法的术语。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <returns>查询。</returns>
    public static TermQuery For(string taxonomy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        return new TermQuery { Taxonomy = taxonomy };
    }

    /// <summary>分页。</summary>
    /// <param name="page">页码。</param>
    /// <param name="size">每页条数。</param>
    /// <returns>查询。</returns>
    public TermQuery Paged(int page, int size = DefaultPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        return this with { Page = page, PageSize = Math.Min(size, MaxPageSize) };
    }

    /// <summary>按可查询字段过滤。</summary>
    /// <param name="field">字段名。</param>
    /// <param name="op">比较符。</param>
    /// <param name="value">比较值。</param>
    /// <returns>查询。</returns>
    public TermQuery WhereField(string field, FieldOp op, object value) =>
        this with { FieldFilters = [.. FieldFilters, FieldFilter.Of(field, op, value)] };

    /// <summary>按可查询字段排序；多值取最小值，升降序均缺失值排在末尾，同值按术语 ID 升序。</summary>
    /// <param name="field">字段名。</param>
    /// <param name="descending">是否倒序。</param>
    /// <returns>查询。</returns>
    public TermQuery OrderByFieldValue(string field, bool descending = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return this with { OrderByField = new FieldOrder(field, descending) };
    }
}

/// <summary>一页术语。</summary>
/// <param name="Items">本页术语。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record TermPage(IReadOnlyList<Term> Items, int Page, int PageSize, int Total)
{
    /// <summary>空页。</summary>
    public static TermPage Empty { get; } = new([], 1, TermQuery.DefaultPageSize, 0);

    /// <summary>总页数。</summary>
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

/// <summary>保存术语的结果。</summary>
public sealed record TermSaveResult
{
    private TermSaveResult()
    {
    }

    /// <summary>是否没存成（被否决或校验不通过）。</summary>
    public bool Vetoed => Term is null;

    /// <summary>保存后的术语；没存成为 <see langword="null"/>。</summary>
    public Term? Term { get; private init; }

    /// <summary>原因；成功时为空。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="term">保存后的术语。</param>
    /// <returns>结果。</returns>
    public static TermSaveResult Saved(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return new TermSaveResult { Term = term };
    }

    /// <summary>没存成。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>结果。</returns>
    public static TermSaveResult Rejected(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return new TermSaveResult { Messages = messages };
    }
}

/// <summary>保存术语前，可否决。</summary>
/// <param name="Draft">即将保存的草稿（slug 已生成）。</param>
/// <param name="Before">修改前的术语；新建为 <see langword="null"/>。</param>
public sealed record TermSaving(TermDraft Draft, Term? Before) : VetoableArgs;

/// <summary>术语保存后。</summary>
/// <param name="Term">保存后的术语。</param>
/// <param name="Before">修改前的术语；新建为 <see langword="null"/>。</param>
/// <param name="IsNew">是否新建。</param>
public sealed record TermSaved(Term Term, Term? Before, bool IsNew);

/// <summary>术语钩子。带键的钩子以分类法为键：<c>TermHooks.Saved.For("category")</c>。</summary>
public static class TermHooks
{
    /// <summary>筛选当前用户可在后台术语表单查看和提交的已声明字段。</summary>
    public static readonly AsyncFilterHook<IReadOnlyList<FieldDefinition>, TaxonomyDefinition> AdminFields = new("term.admin-fields");

    /// <summary>从 <see cref="AdminFields"/> 返回的字段中筛选后台新增术语时展示和提交的字段。编辑已有术语时不调用。</summary>
    public static readonly FilterHook<IReadOnlyList<FieldDefinition>, TaxonomyDefinition> AdminCreateFields = new("term.admin-create-fields");

    /// <summary>为有管理权限的用户组织已有术语的编辑字段，沿用正常的表单提交。</summary>
    public static readonly AsyncFilterHook<IReadOnlyList<TermAdminPanel>, Term> AdminPanels = new("term.admin-panels");

    /// <summary>给有管理权限的用户追加术语列表计算列。在术语查询分页之后运行，不影响查询。</summary>
    public static readonly AsyncFilterHook<IReadOnlyList<TermAdminColumn>, TermAdminList> AdminColumns = new("term.admin-columns");

    /// <summary>保存前，可否决。相当于 WordPress 的 <c>pre_insert_term</c>。</summary>
    public static readonly KeyedActionHook<TermSaving> Saving = new("term.saving");

    /// <summary>保存后。相当于 WordPress 的 <c>saved_term</c>。</summary>
    public static readonly KeyedActionHook<TermSaved> Saved = new("term.saved");

    /// <summary>删除后（子术语已挂到它的父术语下，内容关联已解除）。相当于 WordPress 的 <c>delete_term</c>。</summary>
    public static readonly KeyedActionHook<TermRef> Deleted = new("term.deleted");
}

/// <summary>术语的读写入口。请求作用域服务。</summary>
public interface ITermStore
{
    /// <summary>保存（新建或修改）：校验分类法与父术语、生成并保证 slug 唯一、校验字段、<c>Term.Saving</c>（可否决）、并发检查。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    /// <exception cref="ContentException">分类法未注册、父术语不存在或会成环、slug 不合法。</exception>
    /// <exception cref="ContentConflictException">版本号已过时。</exception>
    Task<TermSaveResult> SaveAsync(TermDraft draft, CancellationToken cancellationToken = default);

    /// <summary>按 ID 读取。</summary>
    /// <param name="id">术语 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>术语；不存在为 <see langword="null"/>。</returns>
    Task<Term?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按分类法与 slug 读取。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="slug">slug。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>术语；不存在为 <see langword="null"/>。</returns>
    Task<Term?> FindAsync(string taxonomy, string slug, CancellationToken cancellationToken = default);

    /// <summary>查询一页。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    Task<TermPage> QueryAsync(TermQuery query, CancellationToken cancellationToken = default);

    /// <summary>批量取得分类法各术语的已发布内容数；含后代时同一内容只计一次，不逐术语查询。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="includeDescendants">是否计入同一分类法的后代。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>术语 ID 到数量的映射。</returns>
    Task<IReadOnlyDictionary<long, int>> PublishedCountsAsync(string taxonomy, bool includeDescendants = false, CancellationToken cancellationToken = default);

    /// <summary>某个术语的全部后代（分层分类法），按层级深度与名称。</summary>
    /// <param name="id">术语 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>后代；不存在或没有后代为空。</returns>
    Task<IReadOnlyList<Term>> DescendantsAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 删除：子术语挂到它的父术语下，内容关联解除，触发 <c>Term.Deleted</c>。分类法有默认术语时，只挂着这一条的内容改挂默认术语（同 WordPress <c>wp_delete_term</c>），
    /// 默认术语自己不能删。
    /// </summary>
    /// <param name="id">术语 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    /// <exception cref="ContentException">要删的是分类法的默认术语。</exception>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 分类法的默认术语（<see cref="TaxonomyDefinition.DefaultTerm"/>）：站点设置里选的那一条；没选过或那一条已经不在时按声明的 slug 找，
    /// 还找不到就按站点语言的名称建一条，并记进设置。幂等。
    /// </summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>默认术语；分类法没声明默认术语或没有注册为 <see langword="null"/>。</returns>
    Task<Term?> DefaultAsync(string taxonomy, CancellationToken cancellationToken = default);

    /// <summary>换默认术语（设置 → 撰写的「默认文章分类」）。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="termId">新的默认术语。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    /// <exception cref="ContentException">分类法没有默认术语，或术语不存在、不属于这个分类法。</exception>
    Task SetDefaultAsync(string taxonomy, long termId, CancellationToken cancellationToken = default);

    /// <summary>某条内容挂着的术语，按分类法分组、按关联顺序。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类法 → 术语。</returns>
    Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ForContentAsync(long contentId, CancellationToken cancellationToken = default);

    /// <summary>一批内容挂着的术语（列表页一次取完）。</summary>
    /// <param name="contentIds">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容 ID → 分类法 → 术语；没挂术语的内容不在结果里。</returns>
    Task<IReadOnlyDictionary<long, IReadOnlyDictionary<string, IReadOnlyList<Term>>>> ForContentsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default);
}

/// <summary>回填某个分类法的术语字段索引（已有术语后才把字段标成可查询时用）。</summary>
public interface ITermIndexer
{
    /// <summary>分批重算某个分类法全部术语的索引行。幂等。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>处理的术语数。</returns>
    Task<int> ReindexAsync(string taxonomy, CancellationToken cancellationToken = default);
}

/// <summary>内容的术语关联（分类法 → 术语 ID）的比较。</summary>
public static class ContentTerms
{
    /// <summary>两组关联是否相同：分类法相同，每个分类法下的 ID 序列相同。</summary>
    /// <param name="left">一组。</param>
    /// <param name="right">另一组。</param>
    /// <returns>相同为 <see langword="true"/>。</returns>
    public static bool Equal(IReadOnlyDictionary<string, IReadOnlyList<long>> left, IReadOnlyDictionary<string, IReadOnlyList<long>> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (taxonomy, ids) in left)
        {
            if (!right.TryGetValue(taxonomy, out var other) || !ids.SequenceEqual(other))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>与 <see cref="Equal"/> 一致的哈希。</summary>
    /// <param name="terms">关联。</param>
    /// <returns>哈希。</returns>
    public static int Hash(IReadOnlyDictionary<string, IReadOnlyList<long>> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var hash = 0;
        foreach (var (taxonomy, ids) in terms)
        {
            var inner = 17;
            foreach (var id in ids)
            {
                inner = HashCode.Combine(inner, id);
            }

            hash ^= HashCode.Combine(taxonomy, inner);
        }

        return hash;
    }
}
