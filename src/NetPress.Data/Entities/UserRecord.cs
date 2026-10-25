using Microsoft.AspNetCore.Identity;

namespace NetPress.Data.Entities;

/// <summary>用户表 <c>users</c>：ASP.NET Core Identity 的账户，列原样使用；资料在 <see cref="UserProfileRecord"/>。</summary>
public sealed class UserRecord : IdentityUser<long>
{
}

/// <summary>角色表 <c>roles</c>：Identity 的角色加显示名；能力存为类型为 <see cref="CapabilityClaimType"/> 的角色声明。</summary>
public sealed class RoleRecord : IdentityRole<long>
{
    /// <summary>能力在 <c>role_claims</c> 里的声明类型。</summary>
    public const string CapabilityClaimType = "np:capability";

    /// <summary>显示名。</summary>
    public string Label { get; set; } = "";
}

/// <summary>资料表 <c>user_profiles</c>：显示名、slug、简介、头像与插件挂的字段，与用户一对一。</summary>
public sealed class UserProfileRecord : ITimestamped, IVersioned
{
    /// <summary>用户 ID（主键、外键）。</summary>
    public long UserId { get; set; }

    /// <summary>显示名。</summary>
    public required string DisplayName { get; set; }

    /// <summary>slug，全站唯一。</summary>
    public required string Slug { get; set; }

    /// <summary>简介。</summary>
    public string? Bio { get; set; }

    /// <summary>站点（个人网址）。</summary>
    public string? Website { get; set; }

    /// <summary>头像媒体 ID。</summary>
    public long? AvatarMediaId { get; set; }

    /// <summary>字段值 JSON 对象。</summary>
    public required string Fields { get; set; }

    /// <inheritdoc />
    public DateTime CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTime UpdatedAt { get; set; }

    /// <inheritdoc />
    public int Version { get; set; }
}
