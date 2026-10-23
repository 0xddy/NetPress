using Bunit;

namespace NetPress.UI.Tests;

/// <summary>原生下拉、复选框、单选组、开关（规范 C10 / C14 与 admin.css 13b）：变体、状态与 @@bind-Value。</summary>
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
    public Task 下拉空() =>
        Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "landing")
            .Add(x => x.Label, "登录后打开")
            .Add(x => x.Options, Where)
            .Add(x => x.Placeholder, ""));

    [Fact]
    public Task 下拉已选并分组() =>
        Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "landing")
            .Add(x => x.Label, "登录后打开")
            .Add(x => x.Options, Where)
            .Add(x => x.Value, "posts"));

    [Fact]
    public Task 下拉必填带错误() =>
        Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "category")
            .Add(x => x.Label, "文章默认分类")
            .Add(x => x.Required, true)
            .Add(x => x.Options, [new NpOption("gear", "装备"), new NpOption("trip", "行程")])
            .Add(x => x.Placeholder, "选择…")
            .Add(x => x.Error, "必填。"));

    [Fact]
    public Task 下拉带说明与禁用() =>
        Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "timezone")
            .Add(x => x.Label, "时区")
            .Add(x => x.Options, [new NpOption("Asia/Shanghai", "(UTC+08:00) 亚洲 / 上海")])
            .Add(x => x.Value, "Asia/Shanghai")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "现在是 2026-10-23 星期五 17:05。"));

    [Fact]
    public Task 下拉只读按禁用渲染() =>
        Snapshot<NpSelect>(p => p
            .Add(x => x.Name, "timezone")
            .Add(x => x.Label, "时区")
            .Add(x => x.Options, [new NpOption("Asia/Shanghai", "(UTC+08:00) 亚洲 / 上海")])
            .Add(x => x.Value, "Asia/Shanghai")
            .Add(x => x.ReadOnly, true));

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
    public void 下拉绑定值在change后回写()
    {
        string? value = "asc";
        var cut = Render<NpSelect>(p => p
            .Add(x => x.Label, "评论排序")
            .Add(x => x.Options, Order)
            .Bind(x => x.Value, value, v => value = v));

        cut.Find("select").Change("desc");

        Assert.Equal("desc", value);
    }

    [Fact]
    public Task 复选未选() =>
        Snapshot<NpCheckbox>(p => p.Add(x => x.Name, "allow-comments").Add(x => x.Text, "允许评论"));

    [Fact]
    public Task 复选已选() =>
        Snapshot<NpCheckbox>(p => p.Add(x => x.Name, "allow-comments").Add(x => x.Text, "允许评论").Add(x => x.Value, true));

    [Fact]
    public Task 复选带说明() =>
        Snapshot<NpCheckbox>(p => p
            .Add(x => x.Name, "moderate")
            .Add(x => x.Text, "评论须经人工批准")
            .Add(x => x.Value, true)
            .Add(x => x.Help, "新评论先进待审，批准后才显示。"));

    [Fact]
    public Task 复选半选() =>
        Snapshot<NpCheckbox>(p => p
            .Add(x => x.Id, "select-page")
            .Add(x => x.Text, "全选本页")
            .Add(x => x.Indeterminate, true));

    [Fact]
    public Task 复选禁用() =>
        Snapshot<NpCheckbox>(p => p
            .Add(x => x.Name, "force")
            .Add(x => x.Text, "强制安装")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "没有「不检查依赖」能力。"));

    [Fact]
    public Task 复选必填带错误() =>
        Snapshot<NpCheckbox>(p => p
            .Add(x => x.Name, "agree")
            .Add(x => x.Text, "我知道这会删除它的数据")
            .Add(x => x.Required, true)
            .Add(x => x.Error, "要先勾选才能继续。"));

    [Fact]
    public void 复选绑定值在change后回写()
    {
        var value = false;
        var cut = Render<NpCheckbox>(p => p
            .Add(x => x.Text, "允许评论")
            .Bind(x => x.Value, value, v => value = v));

        cut.Find("input").Change(true);

        Assert.True(value);
    }

    [Fact]
    public Task 单选竖排() =>
        Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "order")
            .Add(x => x.Label, "评论排序")
            .Add(x => x.Options, Order)
            .Add(x => x.Value, "asc"));

    [Fact]
    public Task 单选横排() =>
        Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "date-format")
            .Add(x => x.Label, "日期格式")
            .Add(x => x.Options, [new NpOption("iso", "2026-10-23"), new NpOption("zh", "2026 年 10 月 23 日")])
            .Add(x => x.Value, "iso")
            .Add(x => x.Vertical, false));

    [Fact]
    public Task 单选没有组标题时根元素是列表() =>
        Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "visibility")
            .Add(x => x.Options, [new NpOption("public", "公开"), new NpOption("private", "私有") { Description = "只有能读私有内容的人看得到。" }])
            .Add(x => x.Value, "public")
            .AddUnmatched("aria-label", "可见性"));

    [Fact]
    public Task 单选整组禁用() =>
        Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Label, "自动更新")
            .Add(x => x.Options, [new NpOption("security", "安全更新"), new NpOption("minor", "次版本更新")])
            .Add(x => x.Value, "security")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "不可变部署模式下不能改。"));

    [Fact]
    public Task 单选必填带错误() =>
        Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "scope")
            .Add(x => x.Label, "范围")
            .Add(x => x.Required, true)
            .Add(x => x.Options, [new NpOption("same", "与我相同"), new NpOption("pick", "指定能力")])
            .Add(x => x.Error, "选一项。"));

    [Fact]
    public Task 卡片式单选() =>
        Snapshot<NpRadioGroup>(p => p
            .Add(x => x.Name, "home")
            .Add(x => x.Label, "首页显示")
            .Add(x => x.Options, Home)
            .Add(x => x.Value, "latest")
            .Add(x => x.Cards, true));

    [Fact]
    public void 单选绑定值在change后回写()
    {
        string? value = "asc";
        var cut = Render<NpRadioGroup>(p => p
            .Add(x => x.Name, "order")
            .Add(x => x.Options, Order)
            .Bind(x => x.Value, value, v => value = v));

        cut.FindAll("input")[1].Change(true);

        Assert.Equal("desc", value);
    }

    [Fact]
    public Task 开关开() =>
        Snapshot<NpSwitch>(p => p.Add(x => x.Name, "json-ld").Add(x => x.Text, "输出 JSON-LD 结构化数据").Add(x => x.Value, true));

    [Fact]
    public Task 开关关() =>
        Snapshot<NpSwitch>(p => p.Add(x => x.Name, "json-ld").Add(x => x.Text, "输出 JSON-LD 结构化数据"));

    [Fact]
    public Task 开关只有控件时用透传的aria_label() =>
        Snapshot<NpSwitch>(p => p.Add(x => x.Name, "auto-update").Add(x => x.Value, true).AddUnmatched("aria-label", "自动更新"));

    [Fact]
    public Task 开关带说明文字在上() =>
        Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「活动日历」")
            .Add(x => x.Help, "只跟安全更新，主版本仍需手动。")
            .Add(x => x.Top, true));

    [Fact]
    public Task 开关禁用() =>
        Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「表单」")
            .Add(x => x.Value, true)
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "不可变部署模式下不能改。"));

    [Fact]
    public Task 开关切换中() =>
        Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「活动日历」")
            .Add(x => x.Value, true)
            .Add(x => x.Busy, true));

    [Fact]
    public Task 开关失败回弹() =>
        Snapshot<NpSwitch>(p => p
            .Add(x => x.Name, "auto-update")
            .Add(x => x.Text, "自动更新「活动日历」")
            .Add(x => x.Error, "没有保存：网络断开，已恢复为关闭"));

    [Fact]
    public void 开关绑定值在change后回写()
    {
        var value = true;
        var cut = Render<NpSwitch>(p => p
            .Add(x => x.Text, "自动更新")
            .Bind(x => x.Value, value, v => value = v));

        cut.Find("input").Change(false);

        Assert.False(value);
    }
}
