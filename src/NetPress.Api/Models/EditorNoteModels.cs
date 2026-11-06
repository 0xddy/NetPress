using System.Text.Json.Serialization;

namespace NetPress.Api.Models;

/// <summary>批注写入；作者和所属内容始终由已授权请求确定。</summary>
public sealed class EditorNoteWriteRequest
{
    /// <summary>批注或回复正文；解决时可省略，重开时用作状态回复而不改原文。</summary>
    public string? Body { get; set; }

    /// <summary>新回复的根批注 ID；编辑已有记录时忽略。</summary>
    public long? ParentId { get; set; }

    /// <summary>未解决 pending 或已解决 approved；新建时固定 pending。</summary>
    public string? Status { get; set; }

    /// <summary>编辑时必填。</summary>
    public int? Version { get; set; }
}

/// <summary>仅向所属内容编辑者返回的批注数据；不提供访客评论的邮箱、IP 等字段。</summary>
/// <param name="Id">ID。</param>
/// <param name="ContentId">内容。</param>
/// <param name="ParentId">根批注。</param>
/// <param name="UserId">作者身份。</param>
/// <param name="AuthorName">作者名。</param>
/// <param name="Body">受限 HTML 正文。</param>
/// <param name="Status">未解决或已解决。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="UpdatedAt">更新时间。</param>
/// <param name="Version">并发版本。</param>
/// <param name="StatusChange">状态事件 resolved / reopen。</param>
/// <param name="AvatarUrl">真实账户头像或与文章头像相同的 Gravatar 来源。</param>
public sealed record EditorNoteResponse(long Id, long ContentId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? ParentId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? UserId,
    string AuthorName, string Body, string Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? StatusChange, string? AvatarUrl = null);

/// <summary>批注提及候选，只包含公开展示资料，不含邮箱、角色或安全字段。</summary>
/// <param name="Id">账户 ID。</param>
/// <param name="Name">显示名。</param>
/// <param name="Slug">公开短名。</param>
/// <param name="AvatarUrl">头像。</param>
public sealed record EditorNoteUserResponse(long Id, string Name, string Slug, string? AvatarUrl);
