using System.Globalization;

namespace NetPress.Routing;

/// <summary>
/// 草稿预览的地址：<c>/_np/preview/{id}</c> 按前台模板渲染某条内容，不管它是什么状态（回收站除外），
/// 要求登录且能编辑这条内容。后台编辑页的「预览」按钮用 <see cref="Path"/> 拼地址。
/// </summary>
public static class ContentPreview
{
    /// <summary>预览地址的前缀，后面接内容 ID。</summary>
    public const string Prefix = "/_np/preview/";

    /// <summary>某条内容的预览地址。</summary>
    /// <param name="id">内容 ID。</param>
    /// <param name="autosave">是否把最近一条自动保存（标题、摘要、正文、字段）覆盖到内容上再渲染。</param>
    /// <returns>站点相对路径。</returns>
    public static string Path(long id, bool autosave = false) =>
        Prefix + id.ToString(CultureInfo.InvariantCulture) + (autosave ? "?autosave=1" : "");
}
