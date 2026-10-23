using Microsoft.AspNetCore.Components;

namespace NetPress.UI.Tests;

/// <summary>导航类组件（规范 C5）：标签页、分页、分段按钮。</summary>
public sealed class NavigationTests : ComponentTest
{
    [Fact]
    public Task 标签页的当前项是aria_selected() =>
        Snapshot<NpTabs>(p => p
            .Add(t => t.Id, "status")
            .Add(t => t.Label, "按状态筛选")
            .Add(t => t.Value, "draft")
            .Add(t => t.ChildContent, Tabs));

    [Fact]
    public Task 标签页的链接退化() =>
        Snapshot<NpTabs>(p => p
            .Add(t => t.Id, "status")
            .Add(t => t.Label, "按状态筛选")
            .Add(t => t.Value, "all")
            .Add(t => t.ChildContent, LinkTabs));

    [Fact]
    public Task 卡片里的标签页() =>
        Snapshot<NpTabs>(p => p
            .Add(t => t.Id, "theme")
            .Add(t => t.Label, "主题设置")
            .Add(t => t.Card, true)
            .Add(t => t.Value, "options")
            .Add(t => t.ChildContent, Tabs));

    [Fact]
    public Task 分页的首页() =>
        Snapshot<NpPagination>(p => p.Add(x => x.Page, 1).Add(x => x.Total, 128).Add(x => x.PageSize, 20).Add(x => x.UrlFor, Url));

    [Fact]
    public Task 分页的中间页() =>
        Snapshot<NpPagination>(p => p.Add(x => x.Page, 4).Add(x => x.Total, 128).Add(x => x.PageSize, 20).Add(x => x.UrlFor, Url));

    [Fact]
    public Task 分页的末页() =>
        Snapshot<NpPagination>(p => p.Add(x => x.Page, 7).Add(x => x.Total, 128).Add(x => x.PageSize, 20).Add(x => x.UrlFor, Url));

    [Fact]
    public Task 分页的总数为零() =>
        Snapshot<NpPagination>(p => p.Add(x => x.Page, 1).Add(x => x.Total, 0).Add(x => x.PageSize, 20).Add(x => x.UrlFor, Url));

    [Fact]
    public Task 分页改每页条数() =>
        Snapshot<NpPagination>(p => p.Add(x => x.Page, 2).Add(x => x.Total, 486).Add(x => x.PageSize, 50).Add(x => x.UrlFor, Url));

    [Fact]
    public Task 分页没有地址时是按钮() =>
        Snapshot<NpPagination>(p => p.Add(x => x.Page, 2).Add(x => x.PageCount, 7).Add(x => x.Total, 128).Add(x => x.PageSizes, Array.Empty<int>()));

    [Fact]
    public Task 分段按钮是单选框组() =>
        Snapshot<NpSegmented>(p => p
            .Add(s => s.Label, "媒体类型")
            .Add(s => s.Name, "type")
            .Add(s => s.Value, "image")
            .Add(s => s.Options, Types));

    [Fact]
    public Task 分段按钮只有图标() =>
        Snapshot<NpSegmented>(p => p
            .Add(s => s.Label, "视图")
            .Add(s => s.Name, "view")
            .Add(s => s.Value, "table")
            .Add(s => s.IconOnly, true)
            .Add(s => s.Options, Views));

    [Fact]
    public Task 分段按钮的链接形态() =>
        Snapshot<NpSegmented>(p => p
            .Add(s => s.Label, "视图")
            .Add(s => s.Value, "grid")
            .Add(s => s.UrlFor, static value => "/admin/media?view=" + value)
            .Add(s => s.Options, Views));

    [Fact]
    public Task 分段按钮整组禁用() =>
        Snapshot<NpSegmented>(p => p
            .Add(s => s.Label, "视图")
            .Add(s => s.Name, "view")
            .Add(s => s.Value, "table")
            .Add(s => s.Disabled, true)
            .Add(s => s.Options, Views));

    private static Func<int, string> Url => static page => "/admin/content/post?page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static IReadOnlyList<NpSegment> Views => [new NpSegment("table", "表格", "list"), new NpSegment("grid", "网格", "grid")];

    private static IReadOnlyList<NpSegment> Types => [new NpSegment("all", "全部"), new NpSegment("image", "图片"), new NpSegment("video", "视频")];

    private static RenderFragment Tabs => static builder =>
    {
        builder.OpenComponent<NpTab>(0);
        builder.AddComponentParameter(1, nameof(NpTab.Value), "all");
        builder.AddComponentParameter(2, nameof(NpTab.Label), "全部");
        builder.AddComponentParameter(3, nameof(NpTab.Count), 128);
        builder.AddComponentParameter(4, nameof(NpTab.ChildContent), (RenderFragment)(static b => b.AddContent(0, "全部的内容")));
        builder.CloseComponent();
        builder.OpenComponent<NpTab>(5);
        builder.AddComponentParameter(6, nameof(NpTab.Value), "draft");
        builder.AddComponentParameter(7, nameof(NpTab.Label), "草稿");
        builder.AddComponentParameter(8, nameof(NpTab.Count), 3);
        builder.AddComponentParameter(9, nameof(NpTab.ChildContent), (RenderFragment)(static b => b.AddContent(0, "草稿的内容")));
        builder.CloseComponent();
        builder.OpenComponent<NpTab>(10);
        builder.AddComponentParameter(11, nameof(NpTab.Value), "options");
        builder.AddComponentParameter(12, nameof(NpTab.Label), "选项");
        builder.AddComponentParameter(13, nameof(NpTab.Icon), "settings");
        builder.AddComponentParameter(14, nameof(NpTab.ChildContent), (RenderFragment)(static b => b.AddContent(0, "选项的内容")));
        builder.CloseComponent();
    };

    private static RenderFragment LinkTabs => static builder =>
    {
        builder.OpenComponent<NpTab>(0);
        builder.AddComponentParameter(1, nameof(NpTab.Value), "all");
        builder.AddComponentParameter(2, nameof(NpTab.Label), "全部");
        builder.AddComponentParameter(3, nameof(NpTab.Count), 128);
        builder.AddComponentParameter(4, nameof(NpTab.Href), "/admin/content/post?status=all");
        builder.AddComponentParameter(5, nameof(NpTab.ChildContent), (RenderFragment)(static b => b.AddContent(0, "全部的内容")));
        builder.CloseComponent();
        builder.OpenComponent<NpTab>(6);
        builder.AddComponentParameter(7, nameof(NpTab.Value), "draft");
        builder.AddComponentParameter(8, nameof(NpTab.Label), "草稿");
        builder.AddComponentParameter(9, nameof(NpTab.Count), 3);
        builder.AddComponentParameter(10, nameof(NpTab.Href), "/admin/content/post?status=draft");
        builder.AddComponentParameter(11, nameof(NpTab.ChildContent), (RenderFragment)(static b => b.AddContent(0, "草稿的内容")));
        builder.CloseComponent();
    };
}
