using NetPress.Kernel;

namespace NetPress.Admin;

/// <summary>后台页面引用的静态资源地址（带版本串做缓存失效）。</summary>
public static class AdminAssets
{
    private static readonly string Version = Uri.EscapeDataString(NetPressVersion.Current.ToNormalizedString());

    /// <summary>NP/UI 样式表。</summary>
    public static string Css { get; } = "/_content/NetPress.UI/npui.css?v=" + Version;

    /// <summary>NP/UI 行为脚本（ES 模块）。</summary>
    public static string Js { get; } = "/_content/NetPress.UI/npui.js?v=" + Version;

    /// <summary>核心页面专用版式（pg-*）。</summary>
    public static string PagesCss { get; } = "/_content/NetPress.Admin/admin.css?v=" + Version;

    internal static string BrandMark { get; } = "/_content/NetPress.Admin/netpress-mark.svg?v=" + Version;
}
