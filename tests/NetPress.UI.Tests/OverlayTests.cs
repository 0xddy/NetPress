namespace NetPress.UI.Tests;

/// <summary>浮层类组件（规范 C8）：对话框的四档宽度与提示框的四个方向各一张快照；对话框的六种变体、折叠面板的开合各合成一个场景；提示框显示出来给规范页用。</summary>
public sealed class OverlayTests : ComponentTest
{
    [Theory]
    [InlineData(NpDialog.DialogSize.Sm)]
    [InlineData(NpDialog.DialogSize.Md)]
    [InlineData(NpDialog.DialogSize.Lg)]
    [InlineData(NpDialog.DialogSize.Xl)]
    public Task 对话框的四档宽度(NpDialog.DialogSize size) =>
        Snapshot<NpDialog>(p => p
            .Add(d => d.Id, "deactivate")
            .Add(d => d.Title, "停用插件「表单」？")
            .Add(d => d.Size, size)
            .AddChildContent("<p>前台表单停止工作；数据保留，重新启用即恢复。</p>")
            .Add(d => d.Footer, "<button type=\"button\" class=\"np-btn\">取消</button><button type=\"button\" class=\"np-btn np-btn--primary\">停用</button>"), size.ToString());

    [Fact]
    public async Task 对话框的变体()
    {
        // —— 步骤：危险确认是 alertdialog 加红图标 ——
        await Snapshot<NpDialog>(p => p
            .Add(d => d.Id, "purge")
            .Add(d => d.Title, "永久删除 3 条评论？")
            .Add(d => d.Size, NpDialog.DialogSize.Sm)
            .Add(d => d.Danger, true)
            .AddChildContent("<p>5 条回复会一起删除，不能恢复。</p>")
            .Add(d => d.Footer, "<button type=\"button\" class=\"np-btn\">取消</button><button type=\"button\" class=\"np-btn np-btn--danger\">永久删除</button>"), "危险确认");

        // —— 步骤：静态页里直接打开 ——
        await Snapshot<NpDialog>(p => p
            .Add(d => d.Id, "leave")
            .Add(d => d.Title, "有改动还没保存")
            .Add(d => d.Open, true)
            .AddChildContent("<p>离开这一页，改动会丢失。</p>")
            .Add(d => d.FooterStart, "<button type=\"button\" class=\"np-btn np-btn--ghost\">不保存，离开</button>")
            .Add(d => d.Footer, "<button type=\"button\" class=\"np-btn np-btn--primary\">继续编辑</button>"), "直接打开");

        // —— 步骤：带副标题与关闭按钮 ——
        await Snapshot<NpDialog>(p => p
            .Add(d => d.Id, "token")
            .Add(d => d.Title, "令牌「同步脚本」已创建")
            .Add(d => d.Sub, "令牌只显示这一次。")
            .Add(d => d.Icon, "key")
            .Add(d => d.Closable, true)
            .AddChildContent("<p>复制后保存到别处。</p>"), "副标题与关闭");

        // —— 步骤：进行中转圈并 aria-busy ——
        await Snapshot<NpDialog>(p => p
            .Add(d => d.Id, "activating")
            .Add(d => d.Title, "正在启用「表单」…")
            .Add(d => d.Sub, "重建站点运行时，通常不到一秒。")
            .Add(d => d.Size, NpDialog.DialogSize.Sm)
            .Add(d => d.Busy, true), "进行中");

        // —— 步骤：成功用绿图标 ——
        await Snapshot<NpDialog>(p => p
            .Add(d => d.Id, "activated")
            .Add(d => d.Title, "「表单」已启用")
            .Add(d => d.Tone, NpTone.Success)
            .Add(d => d.Size, NpDialog.DialogSize.Sm)
            .Add(d => d.Footer, "<button type=\"button\" class=\"np-btn np-btn--primary\">完成</button>"), "成功");

        // —— 步骤：正文不加内边距 ——
        await Snapshot<NpDialog>(p => p
            .Add(d => d.Id, "picker")
            .Add(d => d.Title, "选择媒体")
            .Add(d => d.Size, NpDialog.DialogSize.Xl)
            .Add(d => d.Flush, true)
            .AddChildContent("<div class=\"np-media-grid\"></div>"), "不加内边距");
    }

    [Fact]
    public async Task 折叠面板()
    {
        // —— 步骤：展开时带 open ——
        await Snapshot<NpCollapse>(p => p
            .Add(c => c.Id, "publish")
            .Add(c => c.Title, "发布")
            .Add(c => c.Open, true)
            .AddChildContent("<p>草稿</p>")
            .Add(c => c.Footer, "<button type=\"button\" class=\"np-btn np-btn--primary\">发布</button>"), "展开");

        // —— 步骤：收起时没有 open ——
        await Snapshot<NpCollapse>(p => p.Add(c => c.Id, "terms").Add(c => c.Title, "分类").AddChildContent("<p>装备</p>"), "收起");
    }

    [Theory]
    [InlineData("top")]
    [InlineData("bottom")]
    [InlineData("left")]
    [InlineData("right")]
    public Task 提示框的四个方向(string placement) =>
        Snapshot<NpTooltip>(p => p
            .Add(t => t.Id, "copy")
            .Add(t => t.Text, "复制链接")
            .Add(t => t.Placement, placement)
            .AddChildContent("<button type=\"button\" class=\"np-icon-btn\" aria-label=\"复制链接\"></button>"), placement);

    [Fact]
    public Task 提示框显示出来给规范页用() =>
        Snapshot<NpTooltip>(p => p
            .Add(t => t.Id, "paused")
            .Add(t => t.Text, "10 分钟内出错 5 次 · 今天 09:12")
            .Add(t => t.Open, true)
            .AddChildContent("<span class=\"np-badge np-badge--danger\">已暂停</span>"));
}
