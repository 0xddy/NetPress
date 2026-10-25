namespace NetPress.Admin.Components.Pages.UiSpec;

/// <summary>
/// 规范页 /admin/ui 的目录：基础 → 组件 → 页面范式，组件下再按用途分几段。左侧导航与各节的标题都从这里取；
/// 锚点 <c>ui-c1</c>…<c>ui-c14</c> 沿用旧规范板的编号（测试按它们找分节），新加的组件用自己的名字。
/// </summary>
internal static class UiToc
{
    /// <summary>全部分组。</summary>
    public static IReadOnlyList<UiTocGroup> Groups { get; } =
    [
        new("基础", [
            new(null, [new("ui-color", "颜色"), new("ui-type", "字体"), new("ui-size", "尺寸与圆角"), new("ui-icons", "图标")]),
        ]),
        new("组件", [
            new("通用", [new("ui-c1", "按钮"), new("ui-c4", "标签、徽标与容器"), new("ui-postbox", "编辑框")]),
            new("表单", [
                new("ui-c2", "输入框"), new("ui-c10", "选择器"), new("ui-c14", "复选、单选与开关"), new("ui-c11", "日期与时间"),
                new("ui-c3", "表单布局与校验"), new("ui-settings", "设置表"),
            ]),
            new("数据", [new("ui-table", "表格"), new("ui-c6", "工具条"), new("ui-pager", "分页"), new("ui-views", "视图链接"), new("ui-search", "搜索框")]),
            new("导航", [new("ui-header", "页头"), new("ui-c5", "标签页与分段"), new("ui-screen", "显示选项"), new("ui-c9", "外壳")]),
            new("反馈", [new("ui-c7", "提示与状态"), new("ui-c8", "浮层与对话框"), new("ui-c12", "通知"), new("ui-c13", "上传与时间线")]),
        ]),
        new("页面范式", [
            new(null, [new("ui-p-list", "列表页"), new("ui-p-publish", "经典编辑页「发布」框"), new("ui-p-settings", "设置页")]),
        ]),
    ];

    /// <summary>某个锚点的标题。</summary>
    /// <param name="anchor">锚点（元素 id）。</param>
    /// <returns>标题；目录里没有时原样返回锚点。</returns>
    public static string Label(string anchor) =>
        Groups.SelectMany(static g => g.Parts).SelectMany(static p => p.Entries).FirstOrDefault(e => e.Anchor == anchor)?.Label ?? anchor;
}

/// <summary>目录的一组（「基础」「组件」「页面范式」）。</summary>
/// <param name="Label">组名。</param>
/// <param name="Parts">组里的几段。</param>
internal sealed record UiTocGroup(string Label, IReadOnlyList<UiTocPart> Parts);

/// <summary>组里的一段（「表单」「数据」…）；只有一段的组不写段名。</summary>
/// <param name="Label">段名；<see langword="null"/> 不显示。</param>
/// <param name="Entries">各节。</param>
internal sealed record UiTocPart(string? Label, IReadOnlyList<UiTocEntry> Entries);

/// <summary>目录里的一节。</summary>
/// <param name="Anchor">锚点（节的 id）。</param>
/// <param name="Label">标题。</param>
internal sealed record UiTocEntry(string Anchor, string Label);
