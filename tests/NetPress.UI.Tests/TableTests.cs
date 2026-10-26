namespace NetPress.UI.Tests;

/// <summary>数据视图（规范 C6）：静态表格的四种样子、空态行与骨架行、工具条的两种样子各合成一个场景。</summary>
public sealed class TableTests : ComponentTest
{
    private const string Header = "<tr><th>标题</th><th>作者</th><th>日期</th></tr>";

    private const string Rows = "<tr><td><a class=\"np-cell-title\" href=\"#\">秋日登山装备清单</a></td><td>周以宁</td><td class=\"np-soft\">10-20</td></tr>";

    [Fact]
    public async Task 表格()
    {
        // —— 步骤：表格外面有横向滚动的壳 ——
        await Snapshot<NpTable>(p => p.Add(t => t.Caption, "文章列表").Add(t => t.Header, Header).AddChildContent(Rows), "横向滚动的壳");

        // —— 步骤：紧凑的表格 ——
        await Snapshot<NpTable>(p => p.Add(t => t.Compact, true).Add(t => t.Header, Header).AddChildContent(Rows), "紧凑");

        // —— 步骤：单元格居中的表格 ——
        await Snapshot<NpTable>(p => p.Add(t => t.Middle, true).Add(t => t.Compact, true).Add(t => t.Header, Header).AddChildContent(Rows), "单元格居中");

        // —— 步骤：没有表头的表格 ——
        await Snapshot<NpTable>(p => p.AddChildContent(Rows), "没有表头");
    }

    [Fact]
    public async Task 表格的空态与骨架行()
    {
        // —— 步骤：空态行跨全部列 ——
        await Snapshot<NpTable>(p => p
            .Add(t => t.Header, Header)
            .AddChildContent<NpTableEmpty>(e => e
                .Add(x => x.Columns, 3)
                .Add(x => x.Title, "还没有文章")
                .Add(x => x.Icon, "posts")
                .Add(x => x.Actions, "<a class=\"np-btn np-btn--primary\" href=\"/admin/content/post/new\">写文章</a>")), "空态行跨全部列");

        // —— 步骤：筛选没有结果的空态行 ——
        await Snapshot<NpTable>(p => p
            .Add(t => t.Header, Header)
            .AddChildContent<NpTableEmpty>(e => e
                .Add(x => x.Columns, 3)
                .Add(x => x.Title, "没有匹配的文章")
                .Add(x => x.Icon, "search")
                .Add(x => x.ChildContent, "改一改筛选条件再看看。")
                .Add(x => x.Actions, "<button type=\"button\" class=\"np-btn\">清除筛选</button>")), "筛选没有结果");

        // —— 步骤：骨架行 ——
        await Snapshot<NpTable>(p => p
            .Add(t => t.Header, Header)
            .AddChildContent<NpSkeleton>(s => s.Add(x => x.Rows, 3).Add(x => x.Columns, 3)), "骨架行");
    }

    [Fact]
    public async Task 工具条()
    {
        // —— 步骤：四段都有 ——
        await Snapshot<NpToolbar>(p => p
            .Add(t => t.Bulk, "<span class=\"np-bulk__count\">已选 2 项</span><button type=\"button\" class=\"np-btn\">应用</button>")
            .AddChildContent("<button type=\"button\" class=\"np-btn\">更多筛选</button>")
            .Add(t => t.Search, "<input class=\"np-input\" type=\"search\" name=\"q\" />")
            .Add(t => t.End, "<button type=\"button\" class=\"np-icon-btn np-icon-btn--outline\" aria-label=\"列设置\"></button>"), "四段");

        // —— 步骤：只有筛选 ——
        await Snapshot<NpToolbar>(p => p.AddChildContent("<button type=\"button\" class=\"np-btn\">更多筛选</button>"), "只有筛选");
    }
}
