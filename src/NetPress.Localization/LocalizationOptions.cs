namespace NetPress.Localization;

/// <summary>翻译子系统的配置（配置节 <c>Localization</c>）。</summary>
public sealed class LocalizationOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Localization";

    /// <summary>
    /// 站点管理员放自己翻译表的目录：<c>{域}-{语言}.po</c>（如 <c>netpress-en-US.po</c>、<c>my-plugin-fr-FR.po</c>），
    /// 同域同语言时盖过程序集与插件自带的。宿主缺省是数据目录下的 <c>languages/</c>；为空就不看。
    /// </summary>
    public string? LanguagesDirectory { get; set; }

    /// <summary>源语言（代码里原文的语言）：请求的语言等于它时不查翻译表、直接出原文。</summary>
    public string SourceLocale { get; set; } = "zh-CN";
}
