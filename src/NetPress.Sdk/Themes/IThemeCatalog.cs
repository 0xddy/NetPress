namespace NetPress.Themes;

/// <summary>主题目录（已安装主题的清单），给 API 与后台列主题、切主题用。每个 Shell 可注入。</summary>
public interface IThemeCatalog
{
    /// <summary>全部主题。</summary>
    /// <returns>清单。</returns>
    IReadOnlyList<ThemeManifest> List();

    /// <summary>按 ID 找。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>清单；没有为 <see langword="null"/>。</returns>
    ThemeManifest? Find(string id);
}
