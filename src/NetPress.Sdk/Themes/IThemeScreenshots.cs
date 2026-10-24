namespace NetPress.Themes;

/// <summary>
/// 主题截图地址：主题目录 <c>assets/</c> 下的 <c>screenshot.png</c> / <c>.jpg</c> / <c>.jpeg</c> / <c>.webp</c>
/// （唯一会被静态资源管线按 <c>/_themes/{id}/{version}/…</c> 暴露的目录），没有这个文件就是没有截图。
/// 后台主题页的卡片网格与 REST 的主题列表共用同一份解析，实现在 <c>NetPress.Theming</c>。
/// </summary>
public interface IThemeScreenshots
{
    /// <summary>某个主题的截图地址。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <returns>地址；主题不存在或没有截图为 <see langword="null"/>。</returns>
    string? Url(string themeId);
}
