using System.Text.Json;

namespace NetPress.Themes;

/// <summary>一份已保存的主题样式快照。布局选项和区域内容独立于样式历史。</summary>
/// <param name="Version">保存时的主题设置版本。</param>
/// <param name="SavedAt">保存时间。</param>
/// <param name="Author">保存人，旧设置可以没有。</param>
/// <param name="Variation">已选风格。</param>
/// <param name="Styles">完整的用户全局样式。</param>
public sealed record ThemeStyleRevision(int Version, DateTimeOffset SavedAt, string? Author, string? Variation, JsonElement? Styles);

/// <summary>当前设置的并发版本和由新到旧的已保存样式。</summary>
/// <param name="Version">设置行版本，尚未保存为 -1。</param>
/// <param name="Settings">同一版本的设置快照。</param>
/// <param name="Revisions">可预览的样式快照。</param>
public sealed record ThemeStyleTimeline(int Version, ThemeSettings Settings, IReadOnlyList<ThemeStyleRevision> Revisions);

/// <summary>设计工作区使用的已保存样式历史与带版本的保存操作。</summary>
public interface IThemeStyleHistory
{
    /// <summary>读取主题样式时间线。</summary>
    Task<ThemeStyleTimeline> ListAsync(string themeId, CancellationToken cancellationToken);

    /// <summary>原子保存经过校验的草稿。版本过期时返回空引用。</summary>
    Task<ThemeSettingsSaveResult?> SaveAsync(string themeId, ThemeSettings settings, int expectedVersion, CancellationToken cancellationToken);
}
