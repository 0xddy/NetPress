using Bunit;

namespace NetPress.UI.Tests;

/// <summary>原生下拉、复选框、单选组、开关（规范 C10 / C14 与 admin.css 13b）：下拉的三档尺寸各一张快照；每种控件的变体与状态合成一个场景；四种控件的 @@bind-Value 合成一个。</summary>
public sealed class ChoiceTests : ComponentTest
{
    private static readonly IReadOnlyList<NpOption> Where =
    [
        new("dashboard", "仪表盘", Group: "内容"),
        new("posts", "文章", Group: "内容"),
        new("themes", "主题", Group: "外观"),
        new("export", "导出（需要导出能力）", Disabled: true, Group: "工具"),
    ];

    private static readonly IReadOnlyList<NpOption> Order =
    [
        new("asc", "最早的在前"),
        new("desc", "最新的在前"),
        new("likes", "按点赞数") { Description = "需要先启用评论点赞。" },
    ];

    private static readonly IReadOnlyList<NpOption> Home =
    [
        new("latest", "最新文章") { Description = "按发布时间列出，每页 10 篇。" },
        new("page", "固定页面") { Description = "选一个页面当首页，文章列表另放一页。" },
        new("two-col", "两栏：文章 + 侧栏", Disabled: true) { Description = "Aurora 1.0 没有带侧栏的首页模板。" },
    ];

    [Fact]
    public async Task 下拉()
    {
        // —— 步骤：空 ——
        await Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "landing")
            .Add(x => x.Label, "登录后打开")
            .Add(x => x.Options, Where)
            .Add(x => x.Placeholder, ""), "空");

        // —— 步骤：已选并分组 ——
        await Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "landing")
            .Add(x => x.Label, "登录后打开")
            .Add(x => x.Options, Where)
            .Add(x => x.Value, "posts"), "已选并分组");

        // —— 步骤：必填带错误 ——
        await Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "category")
            .Add(x => x.Label, "文章默认分类")
            .Add(x => x.Required, true)
            .Add(x => x.Options, [new NpOption("gear", "装备"), new NpOption("trip", "行程")])
            .Add(x => x.Placeholder, "选择…")
            .Add(x => x.Error, "必填。"), "必填带错误");

        // —— 步骤：带说明与禁用 ——
        await Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "timezone")
            .Add(x => x.Label, "时区")
            .Add(x => x.Options, [new NpOption("Asia/Shanghai", "(UTC+08:00) 亚洲 / 上海")])
            .Add(x => x.Value, "Asia/Shanghai")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "现在是 2026-10-23 星期五 17:05。"), "带说明与禁用");

        // —— 步骤：只读按禁用渲染 ——
        await Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "timezone")
            .Add(x => x.Label, "时区")
            .Add(x => x.Options, [new NpOption("Asia/Shanghai", "(UTC+08:00) 亚洲 / 上海")])
            .Add(x => x.Value, "Asia/Shanghai")
            .Add(x => x.ReadOnly, true), "只读按禁用渲染");
    }

    [Theory]
    [InlineData(NpSize.Sm)]
    [InlineData(NpSize.Md)]
    [InlineData(NpSize.Lg)]
    public Task 下拉尺寸(NpSize size) =>
        Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "per-page")
            .Add(x => x.Label, "每页")
            .Add(x => x.Options, [new NpOption("20", "20"), new NpOption("50", "50")])
            .Add(x => x.Value, "20")
            .Add(x => x.Size, size)
            .Add(x => x.Auto, size == NpSize.Sm), size.ToString());

    [Fact]
    public async Task 复选框()
    {
        // —— 步骤：未选 ——
        await Snapshot<NpCheckbox>(p => p.Add(x => x.Name, "allow-comments").Add(x => x.Text, "允许评论"), "未选");

        // —— 步骤：已选 ——
        await Snapshot<NpCheckbox>(p => p.Add(x => x.Name, "allow-comments").Add(x => x.Text, "允许评论").Add(x => x.Value, true), "已选");

        // —— 步骤：带说明 ——
        await Snapshot<NpCheckbox>(p => p
            .Add(x => x.Name, "moderate")
            .Add(x => x.Text, "评论须经人工批准")
            .Add(x => x.Value, true)
            .Add(x => x.Help, "新评论先进待审，批准后才显示。"), "带说明");

        // —— 步骤：半选 ——
        await Snapshot<NpCheckbox>(p => p
            .Add(x => x.Id, "select-page")
            .Add(x => x.Text, "全选本页")
            .Add(x => x.Indeterminate, true), "半选");

        // —— 步骤：禁用 ——
        await Snapshot<NpCheckbox>(p => p
            .Add(x => x.Name, "force")
            .Add(x => x.Text, "强制安装")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "没有「不检查依赖」能力。"), "禁用");

        // —— 步骤：必填带错误 ——
        await Snapshot<NpCheckbox>(p => p
            .Add(x => x.Name, "agree")
            .Add(x => x.Text, "我知道这会删除它的数据")
            .Add(x => x.Required, true)
            .Add(x => x.Error, "要先勾选才能继续。"), "必填带错误");
    }

    [Fact]
    public async Task 单选组()
    {
        // —— 步骤：竖排 ——
        await Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "order")
            .Add(x => x.Label, "评论排序")
            .Add(x => x.Options, Order)
            .Add(x => x.Value, "asc"), "竖排");

        // —— 步骤：横排 ——
        await Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "date-format")
            .Add(x => x.Label, "日期格式")
            .Add(x => x.Options, [new NpOption("iso", "2026-10-23"), new NpOption("zh", "2026 年 10 月 23 日")])
            .Add(x => x.Value, "iso")
            .Add(x => x.Vertical, false), "横排");

        // —— 步骤：没有组标题时根元素是列表 ——
        await Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "visibility")
            .Add(x => x.Options, [new NpOption("public", "公开"), new NpOption("private", "私有") { Description = "只有能读私有内容的人看得到。" }])
            .Add(x => x.Value, "public")
            .AddUnmatched("aria-label", "可见性"), "没有组标题");

        // —— 步骤：整组禁用 ——
        await Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Label, "自动更新")
            .Add(x => x.Options, [new NpOption("security", "安全更新"), new NpOption("minor", "次版本更新")])
            .Add(x => x.Value, "security")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "不可变部署模式下不能改。"), "整组禁用");

        // —— 步骤：必填带错误 ——
        await Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "scope")
            .Add(x => x.Label, "范围")
            .Add(x => x.Required, true)
            .Add(x => x.Options, [new NpOption("same", "与我相同"), new NpOption("pick", "指定能力")])
            .Add(x => x.Error, "选一项。"), "必填带错误");

        // —— 步骤：卡片式 ——
        await Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "home")
            .Add(x => x.Label, "首页显示")
            .Add(x => x.Options, Home)
            .Add(x => x.Value, "latest")
            .Add(x => x.Cards, true), "卡片式");
    }

    [Fact]
    public async Task 开关()
    {
        // —— 步骤：开 ——
        await Snapshot<NpSwitch>(p => p.Add(x => x.Name, "json-ld").Add(x => x.Text, "输出 JSON-LD 结构化数据").Add(x => x.Value, true), "开");

        // —— 步骤：关 ——
        await Snapshot<NpSwitch>(p => p.Add(x => x.Name, "json-ld").Add(x => x.Text, "输出 JSON-LD 结构化数据"), "关");

        // —— 步骤：只有控件时用透传的 aria-label ——
        await Snapshot<NpSwitch>(p => p.Add(x => x.Name, "auto-update").Add(x => x.Value, true).AddUnmatched("aria-label", "自动更新"), "透传的aria_label");

        // —— 步骤：带说明文字在上 ——
        await Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「活动日历」")
            .Add(x => x.Help, "只跟安全更新，主版本仍需手动。")
            .Add(x => x.Top, true), "带说明文字在上");

        // —— 步骤：禁用 ——
        await Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「表单」")
            .Add(x => x.Value, true)
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "不可变部署模式下不能改。"), "禁用");

        // —— 步骤：切换中 ——
        await Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「活动日历」")
            .Add(x => x.Value, true)
            .Add(x => x.Busy, true), "切换中");

        // —— 步骤：失败回弹 ——
        await Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「活动日历」")
            .Add(x => x.Error, "没有保存：网络断开，已恢复为关闭"), "失败回弹");
    }

    [Fact]
    public void 绑定值在change后回写()
    {
        // —— 步骤：下拉 ——
        string? order = "asc";
        var select = Render<NpSelect>(p => p
            .Add(x => x.Label, "评论排序")
            .Add(x => x.Options, Order)
            .Bind(x => x.Value, order, v => order = v));
        select.Find("select").Change("desc");
        Assert.Equal("desc", order);

        // —— 步骤：复选框 ——
        var allow = false;
        var checkbox = Render<NpCheckbox>(p => p
            .Add(x => x.Text, "允许评论")
            .Bind(x => x.Value, allow, v => allow = v));
        checkbox.Find("input").Change(true);
        Assert.True(allow);

        // —— 步骤：单选组 ——
        string? picked = "asc";
        var radios = Render<NpRadioGroup>(p => p
            .Add(x => x.Name, "order")
            .Add(x => x.Options, Order)
            .Bind(x => x.Value, picked, v => picked = v));
        radios.FindAll("input")[1].Change(true);
        Assert.Equal("desc", picked);

        // —— 步骤：开关 ——
        var on = true;
        var toggle = Render<NpSwitch>(p => p
            .Add(x => x.Text, "自动更新")
            .Bind(x => x.Value, on, v => on = v));
        toggle.Find("input").Change(false);
        Assert.False(on);
    }
}
