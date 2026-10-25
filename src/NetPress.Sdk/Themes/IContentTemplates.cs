namespace NetPress.Themes;

/// <summary>内容可选的一个自定义模板：主题 <c>theme.json</c> 的 <c>templates.custom</c> 里声明、文件 <c>templates/{name}.liquid</c> 又在的。</summary>
/// <param name="Name">模板名：内容的 <c>Template</c> 存它，模板层级把它排在最前面。</param>
/// <param name="Title">显示名（后台下拉里的文字）。</param>
public sealed record ContentTemplate(string Name, string Title);

/// <summary>
/// 当前主题给某个内容类型的自定义模板清单（同 WordPress 的 <c>get_page_templates()</c>）：后台编辑页、快速编辑、批量编辑的「模板」下拉从这里取，
/// 一个都没有就不出这一项。每个 Shell 可注入。
/// </summary>
public interface IContentTemplates
{
    /// <summary>某个内容类型可选的模板，按显示名排序：子主题同名的遮住父主题的；声明了但文件不在的不算；没有主题为空。</summary>
    /// <param name="type">内容类型名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模板清单。</returns>
    Task<IReadOnlyList<ContentTemplate>> ForTypeAsync(string type, CancellationToken cancellationToken = default);
}
