using System.Text.Json;
using NetPress.Blocks;

namespace NetPress.Contents;

/// <summary>修订的种类。</summary>
public enum RevisionKind
{
    /// <summary>手动保存。</summary>
    Manual,

    /// <summary>发布（状态变为已发布的那次保存）。</summary>
    Publish,

    /// <summary>自动保存：每人每篇只保留一条，不算正式修订。</summary>
    Autosave,
}

/// <summary>一条修订：标题、摘要、正文、字段的完整快照（17「修订」）。</summary>
public sealed record Revision
{
    /// <summary>修订 ID。</summary>
    public required long Id { get; init; }

    /// <summary>所属内容。</summary>
    public required long ContentId { get; init; }

    /// <summary>种类。</summary>
    public required RevisionKind Kind { get; init; }

    /// <summary>保存者用户 ID。</summary>
    public long? AuthorId { get; init; }

    /// <summary>标题。</summary>
    public required string Title { get; init; }

    /// <summary>摘要。</summary>
    public string? Excerpt { get; init; }

    /// <summary>正文区块树。</summary>
    public BlockTree Body { get; init; } = BlockTree.Empty;

    /// <summary>字段值。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>作者自定义文本字段的完整快照，同名值保留顺序。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CustomFields { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>按值比较。</summary>
    /// <param name="other">另一条修订。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(Revision? other) =>
        other is not null
        && Id == other.Id && ContentId == other.ContentId && Kind == other.Kind && AuthorId == other.AuthorId && Title == other.Title
        && Excerpt == other.Excerpt && Body.Equals(other.Body) && ContentFields.Equal(Fields, other.Fields) && ContentFields.EqualCustomFields(CustomFields, other.CustomFields) && CreatedAt == other.CreatedAt;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, ContentId, Kind, Title, Body, ContentFields.Hash(Fields));
}

/// <summary>修订时间线的一项，不含正文、摘要和字段快照。</summary>
/// <param name="Id">修订 ID。</param>
/// <param name="Kind">保存种类。</param>
/// <param name="AuthorId">保存者。</param>
/// <param name="Title">此版本标题。</param>
/// <param name="CreatedAt">保存时间。</param>
public sealed record RevisionHeader(long Id, RevisionKind Kind, long? AuthorId, string Title, DateTimeOffset CreatedAt);

/// <summary>生成了一条修订（手动或发布；自动保存不触发）。</summary>
/// <param name="Revision">修订。</param>
/// <param name="Content">所属内容。</param>
public sealed record ContentRevisionCreated(Revision Revision, ContentRef Content);

/// <summary>从修订恢复后。</summary>
/// <param name="Content">恢复后的内容。</param>
/// <param name="Revision">恢复自哪条修订。</param>
public sealed record ContentRestored(Content Content, Revision Revision);
