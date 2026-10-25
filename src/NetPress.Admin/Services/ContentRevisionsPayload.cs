using System.Text.Json.Serialization;

namespace NetPress.Admin.Services;

/// <summary>修订对比页（P06 / E8）给页面脚本的修订列表：正文按需另取（GET /api/v1/content/{type}/{id}/revisions/{rid}）。</summary>
/// <param name="Current">当前版本。</param>
/// <param name="Revisions">修订（新的在前，含自动保存）。</param>
public sealed record ContentRevisionsPayload(ContentRevisionsCurrent Current, IReadOnlyList<ContentRevisionsItem> Revisions);

/// <summary>当前版本。</summary>
/// <param name="Title">标题。</param>
/// <param name="Author">作者名。</param>
/// <param name="At">保存时刻（简短）。</param>
/// <param name="AtFull">保存时刻（完整）。</param>
/// <param name="Version">版本号。</param>
/// <param name="UserId">看页面的人（用来认出「我的自动保存」）。</param>
public sealed record ContentRevisionsCurrent(string Title, string Author, string At, string AtFull, int Version, long? UserId)
{
    /// <summary>多久以前（WordPress 修订卡片的 timeAgo：「45 分 前」）。</summary>
    public string? Ago { get; init; }

    /// <summary>卡片上的日期（WordPress 的 dateShort：「2026年10月25日 @ 17:20」）。</summary>
    public string? DateShort { get; init; }
}

/// <summary>一条修订。</summary>
/// <param name="Id">修订 ID。</param>
/// <param name="Kind">种类（manual / publish / autosave）。</param>
/// <param name="KindLabel">种类的显示名。</param>
/// <param name="Author">作者名。</param>
/// <param name="AuthorId">作者 ID。</param>
/// <param name="CreatedAt">保存时刻。</param>
/// <param name="At">保存时刻（简短）。</param>
/// <param name="AtFull">保存时刻（完整）。</param>
/// <param name="Title">那一版的标题。</param>
/// <param name="IsCurrent">是不是当前版本那次保存留下的快照（内容与当前相同，缺省不选它来对比）。</param>
public sealed record ContentRevisionsItem(long Id, string Kind, string KindLabel, string Author, long? AuthorId, DateTimeOffset CreatedAt, string At, string AtFull, string Title, bool IsCurrent)
{
    /// <summary>多久以前（「45 分 前」）。</summary>
    public string? Ago { get; init; }

    /// <summary>卡片上的日期（「2026年10月25日 @ 17:20」）。</summary>
    public string? DateShort { get; init; }

    /// <summary>恢复提示里的日期（WordPress wp_post_revision_title：「2026年10月25日 17:20:36」，自动保存带「 [自动保存]」）。</summary>
    public string? RevisionDate { get; init; }
}

/// <summary>页面脚本用的 JSON（驼峰）。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ContentRevisionsPayload))]
public sealed partial class ContentRevisionsJsonContext : JsonSerializerContext;
