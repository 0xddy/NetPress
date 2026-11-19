namespace NetPress.Data.Entities;

/// <summary>主题共享安装的生命周期。卸载证据随数据库一起备份，恢复旧快照不会凭空产生卸载记录。</summary>
public sealed class ThemePackageGenerationRecord
{
    /// <summary>该次安装的唯一标识，升级时沿用。</summary>
    public Guid Id { get; set; }

    /// <summary>主题 ID。</summary>
    public required string ThemeId { get; set; }

    /// <summary>整份包被明确卸载，之后即使重装也保留该证据。</summary>
    public bool Removed { get; set; }
}
