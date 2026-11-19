namespace NetPress.Themes;

/// <summary>按当前请求语言读取活动主题链的翻译，供模板外的主题入口共用。</summary>
public interface IThemeTranslations
{
    /// <summary>在子主题优先的翻译表中查找；归属不在活动主题链中或没有译文时返回空。</summary>
    /// <param name="themeId">声明入口的主题 ID。</param>
    /// <param name="key">原文或翻译键。</param>
    /// <returns>主题译文；未命中时为 <see langword="null"/>，调用方可继续查询插件或核心文本域。</returns>
    string? Find(string themeId, string key);
}
