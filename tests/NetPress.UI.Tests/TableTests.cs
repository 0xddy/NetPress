
namespace NetPress.UI.Tests;

/// <summary>数据视图（规范 C6）：工具条外壳、静态表格、空态行、表格骨架。</summary>
public sealed class TableTests : ComponentTest
{
    private const string Header = "<tr><th>标题</th><th>作者</th><th>日期</th></tr>";

    private const string Rows = "<tr><td><a class=\"np-cell-title\" href=\"#\">秋日登山装备清单</a></td><td>周以宁</td><td class=\"np-soft\">10-20</td></tr>";

    [Fact]
    public Task 表格外面有横向滚动的壳() =>
        Snapshot<NpTable>(p => p.Add(t => t.Caption, "文章列表").Add(t => t.Header, Header).AddChildContent(Rows));

    [Fact]
    public Task 紧凑的表格() =>
        Snapshot<NpTable>(p => p.Add(t => t.Compact, true).Add(t => t.Header, Header).AddChildContent(Rows));

    [Fact]
    public Task 单元格居中的表格() =>
        Snapshot<NpTable>(p => p.Add(t => t.Middle, true).Add(t => t.Compact, true).Add(t => t.Header, Header).AddChildContent(Rows));

    [Fact]
    public Task 没有表头的表格() =>
        Snapshot<NpTable>(p => p.AddChildContent(Rows));

    [Fact]
    public Task 表格的空态行跨全部列() =>
        Snapshot<NpTable>(p => p
            .Add(t => t.Header, Header)
            .AddChildContent<NpTableEmpty>(e => e
                .Add(x => x.Columns, 3)
                .Add(x => x.Title, "还没有文章")
                .Add(x => x.Icon, "posts")
                .Add(x => x.Actions, "<a class=\"np-btn np-btn--primary\" href=\"/admin/content/post/new\">写文章</a>")));

    [Fact]
    public Task 筛选没有结果的空态行() =>
        Snapshot<NpTable>(p => p
            .Add(t => t.Header, Header)
            .AddChildContent<NpTableEmpty>(e => e
                .Add(x => x.Columns, 3)
                .Add(x => x.Title, "没有匹配的文章")
                .Add(x => x.Icon, "search")
                .Add(x => x.ChildContent, "改一改筛选条件再看看。")
                .Add(x => x.Actions, "<button type=\"button\" class=\"np-btn\">清除筛选</button>")));

    [Fact]
    public Task 表格的骨架行() =>
        Snapshot<NpTable>(p => p
            .Add(t => t.Header, Header)
            .AddChildContent<NpSkeleton>(s => s.Add(x => x.Rows, 3).Add(x => x.Columns, 3)));

    [Fact]
    public Task 工具条的四段() =>
        Snapshot<NpToolbar>(p => p
            .Add(t => t.Bulk, "<span class=\"np-bulk__count\">已选 2 项</span><button type=\"button\" class=\"np-btn\">应用</button>")
            .AddChildContent("<button type=\"button\" class=\"np-btn\">更多筛选</button>")
            .Add(t => t.Search, "<input class=\"np-input\" type=\"search\" name=\"q\" />")
            .Add(t => t.End, "<button type=\"button\" class=\"np-icon-btn np-icon-btn--outline\" aria-label=\"列设置\"></button>"));

    [Fact]
    public Task 工具条只有筛选() =>
        Snapshot<NpToolbar>(p => p.AddChildContent("<button type=\"button\" class=\"np-btn\">更多筛选</button>"));
}
