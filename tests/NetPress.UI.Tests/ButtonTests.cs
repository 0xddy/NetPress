using Bunit;

namespace NetPress.UI.Tests;

/// <summary>按钮（规范 C1）：五种变体、三档尺寸各一张快照；整宽 / 禁用 / 加载中 / 链接形态 / 透传属性合成一个场景；图标按钮的三种样子合成一个场景；图标集与缺失图标。</summary>
public sealed class ButtonTests : ComponentTest
{
    [Theory]
    [InlineData(NpVariant.Default)]
    [InlineData(NpVariant.Primary)]
    [InlineData(NpVariant.Ghost)]
    [InlineData(NpVariant.Danger)]
    [InlineData(NpVariant.DangerQuiet)]
    [InlineData(NpVariant.Text)]
    public Task 变体(NpVariant variant) =>
        Snapshot<NpButton>(p => p.Add(b => b.Variant, variant).AddChildContent("保存"), variant.ToString());

    [Theory]
    [InlineData(NpSize.Sm)]
    [InlineData(NpSize.Md)]
    [InlineData(NpSize.Lg)]
    public Task 尺寸(NpSize size) =>
        Snapshot<NpButton>(p => p.Add(b => b.Size, size).Add(b => b.Icon, "plus").AddChildContent("新建"), size.ToString());

    [Fact]
    public async Task 按钮的状态与形态()
    {
        // —— 步骤：整宽的主按钮 ——
        await Snapshot<NpButton>(p => p.Add(b => b.Variant, NpVariant.Primary).Add(b => b.Size, NpSize.Lg).Add(b => b.Block, true).Add(b => b.Type, "submit").AddChildContent("登录"), "整宽的主按钮");

        // —— 步骤：禁用 ——
        await Snapshot<NpButton>(p => p.Add(b => b.Disabled, true).AddChildContent("发布"), "禁用");

        // —— 步骤：加载中输出 aria-busy 并转圈 ——
        await Snapshot<NpButton>(p => p.Add(b => b.Variant, NpVariant.Primary).Add(b => b.Loading, true).Add(b => b.Icon, "send").AddChildContent("正在发布…"), "加载中");

        // —— 步骤：链接形态 ——
        await Snapshot<NpButton>(p => p.Add(b => b.Href, "/admin/content/post/new").Add(b => b.Icon, "plus").AddChildContent("写文章"), "链接形态");

        // —— 步骤：透传属性只加类与数据属性 ——
        await Snapshot<NpButton>(p => p.AddUnmatched("class", "pg-x").AddUnmatched("data-np-x", "1").AddUnmatched("id", "btn").AddChildContent("确定"), "透传属性");
    }

    [Fact]
    public async Task 图标按钮()
    {
        // —— 步骤：普通图标按钮 ——
        await Snapshot<NpIconButton>(p => p.Add(b => b.Icon, "close").Add(b => b.Label, "关闭").Add(b => b.Size, NpSize.Sm), "关闭");

        // —— 步骤：描边的分页图标按钮禁用 ——
        await Snapshot<NpIconButton>(p => p.Add(b => b.Icon, "chevron-left").Add(b => b.Label, "上一页").Add(b => b.Outline, true).Add(b => b.Size, NpSize.Sm).Add(b => b.Disabled, true), "描边禁用");

        // —— 步骤：切换态 ——
        await Snapshot<NpIconButton>(p => p.Add(b => b.Icon, "eye").Add(b => b.Label, "显示密码").Add(b => b.Pressed, false), "切换态");
    }

    [Fact]
    public void 图标集与缺失图标()
    {
        // —— 步骤：没有的图标画缺失图标 ——
        var cut = Render<NpIcon>(p => p.Add(i => i.Name, "no-such-icon"));
        Assert.Equal(NpIcons.Get(NpIcons.Missing), cut.Find("path").GetAttribute("d"));
        Assert.Equal("true", cut.Find("svg").GetAttribute("aria-hidden"));

        // —— 步骤：图标集与规范一致 ——
        Assert.Equal(NpIcons.Count, NpIcons.Names.Count);
        Assert.Contains("dashboard", NpIcons.Names);
        Assert.True(NpIcons.Contains("missing"));

        // —— 步骤：实心与 Dashicon 的名字表按字母序且都查得到 ——
        Assert.NotEmpty(NpIcons.FilledNames);
        Assert.NotEmpty(NpIcons.DashiconNames);
        Assert.Equal(NpIcons.FilledNames.Order(StringComparer.Ordinal), NpIcons.FilledNames);
        Assert.Equal(NpIcons.DashiconNames.Order(StringComparer.Ordinal), NpIcons.DashiconNames);
        Assert.All(NpIcons.FilledNames, static name => Assert.NotNull(NpIcons.FindFilled(name)));
        Assert.All(NpIcons.DashiconNames, static name => Assert.NotNull(NpIcons.FindDashicon(name)));
        Assert.Contains("dashboard", NpIcons.DashiconNames);
    }
}
