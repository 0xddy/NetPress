namespace NetPress.UI;

/// <summary>视图链接（<c>NpViews</c>）的一项：「已发布（3）」。</summary>
/// <param name="Label">名字。</param>
/// <param name="Url">地址。</param>
/// <param name="Count">条数；<see langword="null"/> 不显示括号。</param>
/// <param name="IsCurrent">是不是当前视图。</param>
public sealed record NpViewLink(string Label, string Url, int? Count = null, bool IsCurrent = false);
