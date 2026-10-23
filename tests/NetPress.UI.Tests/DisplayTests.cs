using Microsoft.AspNetCore.Components;

namespace NetPress.UI.Tests;

/// <summary>展示类组件（规范 C4、C7）：状态点、芯片、头像、键值表、进度、代码、骨架、转圈。</summary>
public sealed class DisplayTests : ComponentTest
{
    [Theory]
    [InlineData(NpTone.Neutral)]
    [InlineData(NpTone.Success)]
    [InlineData(NpTone.Warning)]
    [InlineData(NpTone.Danger)]
    [InlineData(NpTone.Info)]
    public Task 状态点的五种色调(NpTone tone) =>
        Snapshot<NpTag>(p => p.Add(t => t.Tone, tone).AddChildContent("运行正常"), tone.ToString());

    [Fact]
    public Task 芯片是键加值带移除按钮() =>
        Snapshot<NpChip>(p => p.Add(c => c.Key, "作者：").Add(c => c.Label, "作者 周以宁").AddChildContent("周以宁"));

    [Fact]
    public Task 芯片的移除可以是链接() =>
        Snapshot<NpChip>(p => p.Add(c => c.Key, "分类：").Add(c => c.Label, "分类 装备").Add(c => c.RemoveHref, "/admin/content/post").AddChildContent("装备"));

    [Fact]
    public Task 静态芯片没有移除按钮() =>
        Snapshot<NpChip>(p => p.Add(c => c.Static, true).AddChildContent("徒步"));

    [Fact]
    public Task 添加筛选的芯片是虚线按钮() =>
        Snapshot<NpChip>(p => p.Add(c => c.Add, true).AddChildContent("添加筛选"));

    [Theory]
    [InlineData(NpSize.Xs)]
    [InlineData(NpSize.Sm)]
    [InlineData(NpSize.Md)]
    [InlineData(NpSize.Lg)]
    public Task 头像的四档尺寸(NpSize size) =>
        Snapshot<NpAvatar>(p => p.Add(a => a.Name, "周以宁").Add(a => a.Size, size), size.ToString());

    [Fact]
    public Task 资料页的大头像() =>
        Snapshot<NpAvatar>(p => p.Add(a => a.Name, "周以宁").Add(a => a.Xl, true));

    [Fact]
    public Task 有图片的头像不再aria_hidden() =>
        Snapshot<NpAvatar>(p => p.Add(a => a.Name, "周以宁").Add(a => a.Src, "/media/avatar/zhou.jpg").Add(a => a.Size, NpSize.Sm));

    [Fact]
    public Task 键值表() =>
        Snapshot<NpDescriptions>(p => p.Add(d => d.ChildContent, Items));

    [Fact]
    public Task 键值表的宽键列() =>
        Snapshot<NpDescriptions>(p => p.Add(d => d.Wide, true).Add(d => d.ChildContent, Items));

    [Theory]
    [InlineData(NpTone.Neutral)]
    [InlineData(NpTone.Success)]
    [InlineData(NpTone.Warning)]
    [InlineData(NpTone.Danger)]
    public Task 进度条的色调(NpTone tone) =>
        Snapshot<NpProgress>(p => p.Add(x => x.Value, 64).Add(x => x.Tone, tone).Add(x => x.Label, "上传进度"), tone.ToString());

    [Fact]
    public Task 细进度条并把超范围的值夹回去() =>
        Snapshot<NpProgress>(p => p.Add(x => x.Value, 140).Add(x => x.Thin, true));

    [Fact]
    public Task 代码块() =>
        Snapshot<NpCode>(p => p.Add(c => c.Text, "{\n  \"version\": 3\n}"));

    [Fact]
    public Task 行内代码() =>
        Snapshot<NpCode>(p => p.Add(c => c.Inline, true).Add(c => c.Text, "content.rendering"));

    [Fact]
    public Task 骨架的文字行() =>
        Snapshot<NpSkeleton>(p => p.Add(s => s.Lines, 3));

    [Fact]
    public Task 骨架的标题加文字行() =>
        Snapshot<NpSkeleton>(p => p.Add(s => s.Title, true).Add(s => s.Lines, 2));

    [Fact]
    public Task 骨架的方块() =>
        Snapshot<NpSkeleton>(p => p.Add(s => s.Box, true));

    [Fact]
    public Task 骨架的圆() =>
        Snapshot<NpSkeleton>(p => p.Add(s => s.Circle, true));

    [Theory]
    [InlineData(NpSize.Sm)]
    [InlineData(NpSize.Md)]
    [InlineData(NpSize.Lg)]
    public Task 转圈的三档尺寸(NpSize size) =>
        Snapshot<NpSpinner>(p => p.Add(s => s.Size, size), size.ToString());

    [Fact]
    public Task 装饰性的转圈只有aria_hidden() =>
        Snapshot<NpSpinner>(p => p.Add(s => s.Decorative, true));

    [Fact]
    public Task 转圈可以改读屏文字() =>
        Snapshot<NpSpinner>(p => p.Add(s => s.Label, "正在检查更新…").Add(s => s.Size, NpSize.Lg));

    private static RenderFragment Items => static builder =>
    {
        builder.OpenComponent<NpDescription>(0);
        builder.AddComponentParameter(1, nameof(NpDescription.Term), "运行实例");
        builder.AddComponentParameter(2, nameof(NpDescription.ChildContent), (RenderFragment)(static b => b.AddContent(0, "第 37 次构建 · 用时 412 ms")));
        builder.CloseComponent();
        builder.OpenComponent<NpDescription>(3);
        builder.AddComponentParameter(4, nameof(NpDescription.Term), "数据库");
        builder.AddComponentParameter(5, nameof(NpDescription.ChildContent), (RenderFragment)(static b => b.AddContent(0, "PostgreSQL 16.4")));
        builder.CloseComponent();
    };
}
