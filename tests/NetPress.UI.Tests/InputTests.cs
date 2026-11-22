using Bunit;

namespace NetPress.UI.Tests;

/// <summary>输入框、多行文本、数字输入（规范 C2 与 admin.css 13a）：三档尺寸各一张快照；输入框的值与状态、附件与变体、多行文本、数字输入各合成一个场景；三种控件的 @@bind-Value 合成一个。</summary>
public sealed class InputTests : ComponentTest
{
    [Fact]
    public async Task 输入框的值与状态()
    {
        // —— 步骤：空 ——
        await Snapshot<NpInput>(p => p.Add(x => x.Name, "site-title").Add(x => x.Label, "站点名").Add(x => x.Placeholder, "例如：山海笔记"), "空");

        // —— 步骤：填值 ——
        await Snapshot<NpInput>(p => p.Add(x => x.Name, "site-title").Add(x => x.Label, "站点名").Add(x => x.Value, "山海笔记"), "填值");

        // —— 步骤：必填 ——
        await Snapshot<NpInput>(p => p.Add(x => x.Name, "email").Add(x => x.Label, "邮箱").Add(x => x.Type, "email").Add(x => x.Required, true), "必填");

        // —— 步骤：带说明 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "slug")
            .Add(x => x.Label, "永久链接")
            .Add(x => x.Value, "autumn-hiking-gear")
            .Add(x => x.Help, "小写字母、数字和连字符。改后旧地址自动跳转。"), "带说明");

        // —— 步骤：错误 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "email")
            .Add(x => x.Label, "邮箱")
            .Add(x => x.Required, true)
            .Add(x => x.Value, "zhou@example")
            .Add(x => x.Error, "邮箱格式不对。"), "错误");

        // —— 步骤：错误与说明都有时 aria-describedby 指两个 id ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Id, "login")
            .Add(x => x.Label, "登录名")
            .Add(x => x.Value, "zhou")
            .Add(x => x.Help, "小写字母和数字。")
            .Add(x => x.Error, "登录名已被占用。"), "错误与说明");

        // —— 步骤：禁用 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "source")
            .Add(x => x.Label, "安装来源")
            .Add(x => x.Value, "nuget.org")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "不可变部署下不能改。"), "禁用");

        // —— 步骤：只读 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "login")
            .Add(x => x.Label, "登录名")
            .Add(x => x.Value, "zhou")
            .Add(x => x.ReadOnly, true)
            .Add(x => x.Help, "创建后不能改。"), "只读");
    }

    [Theory]
    [InlineData(NpSize.Sm)]
    [InlineData(NpSize.Md)]
    [InlineData(NpSize.Lg)]
    public Task 尺寸(NpSize size) =>
        Snapshot<NpInput>(p => p.Add(x => x.Name, "q").Add(x => x.Label, "搜索").Add(x => x.Size, size), size.ToString());

    [Fact]
    public async Task 输入框的附件与变体()
    {
        // —— 步骤：可清除 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "place")
            .Add(x => x.Label, "集合地点")
            .Add(x => x.Value, "太白山汤峪游客中心")
            .Add(x => x.Clearable, true), "可清除");

        // —— 步骤：搜索框带前置图标与清除 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "q")
            .Add(x => x.Label, "搜索评论")
            .Add(x => x.Type, "search")
            .Add(x => x.Icon, "search")
            .Add(x => x.Value, "快门速度")
            .Add(x => x.Clearable, true), "搜索框");

        // —— 步骤：显示密码 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "password")
            .Add(x => x.Label, "新密码")
            .Add(x => x.Type, "password")
            .Add(x => x.ShowPassword, true)
            .Add(x => x.Help, "至少 8 位。"), "显示密码");

        // —— 步骤：清除与显示密码一起时右侧留两个按钮的位置 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "password")
            .Add(x => x.Label, "新密码")
            .Add(x => x.Type, "password")
            .Add(x => x.ShowPassword, true)
            .Add(x => x.Clearable, true), "清除与显示密码");

        // —— 步骤：字数统计 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "seo-title")
            .Add(x => x.Label, "SEO 标题")
            .Add(x => x.Value, "秋日登山装备清单")
            .Add(x => x.MaxLength, 60)
            .Add(x => x.ShowCount, true), "字数统计");

        // —— 步骤：字数超限 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "seo-title")
            .Add(x => x.Label, "SEO 标题")
            .Add(x => x.Value, "秋日登山装备清单：从秦岭到川西")
            .Add(x => x.MaxLength, 10)
            .Add(x => x.ShowCount, true)
            .Add(x => x.Error, "超出 5 个字，搜索结果会截断。"), "字数超限");

        // —— 步骤：前后缀 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "per-page")
            .Add(x => x.Label, "上限")
            .Add(x => x.Type, "number")
            .Add(x => x.Value, "20")
            .Add(x => x.Prefix, "最多")
            .Add(x => x.Suffix, "篇 / 页"), "前后缀");

        // —— 步骤：标题输入 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "title")
            .Add(x => x.Label, "标题")
            .Add(x => x.Value, "秋日登山装备清单")
            .Add(x => x.Title, true)
            .Add(x => x.AutoFocus, true), "标题输入");

        // —— 步骤：等宽只读 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Name, "token")
            .Add(x => x.Label, "令牌")
            .Add(x => x.Value, "np_9f3k2xqz7h1m4c8v")
            .Add(x => x.Mono, true)
            .Add(x => x.ReadOnly, true), "等宽只读");

        // —— 步骤：透传属性到控件 ——
        await Snapshot<NpInput>(p => p
            .Add(x => x.Id, "slug")
            .Add(x => x.Label, "永久链接")
            .AddUnmatched("data-np-slug-from", "title")
            .AddUnmatched("aria-keyshortcuts", "Alt+S"), "透传属性");
    }

    [Fact]
    public async Task 多行文本()
    {
        // —— 步骤：带说明 ——
        await Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "excerpt")
            .Add(x => x.Label, "摘要")
            .Add(x => x.Value, "十月的秦岭已经入秋。")
            .Add(x => x.Help, "留空取正文第一段。"), "基本");

        // —— 步骤：自动长高带字数 ——
        await Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "excerpt")
            .Add(x => x.Label, "摘要")
            .Add(x => x.Value, "十月的秦岭已经入秋。")
            .Add(x => x.AutoSize, true)
            .Add(x => x.MaxLength, 300)
            .Add(x => x.ShowCount, true)
            .Add(x => x.Help, "留空取正文第一段。"), "自动长高带字数");

        // —— 步骤：等宽 ——
        await Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "robots")
            .Add(x => x.Label, "robots 附加规则")
            .Add(x => x.Value, "User-agent: *")
            .Add(x => x.Mono, true)
            .Add(x => x.Rows, 4), "等宽");

        // —— 步骤：错误与禁用 ——
        await Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "excerpt")
            .Add(x => x.Label, "摘要")
            .Add(x => x.Required, true)
            .Add(x => x.Disabled, true)
            .Add(x => x.Error, "必填。"), "错误与禁用");
    }

    [Fact]
    public async Task 数字输入()
    {
        var flexible = Render<NpNumberInput>(p => p.Add(x => x.AllowAnyStep, true).Add(x => x.Min, 0m));
        Assert.Equal("any", flexible.Find("input").GetAttribute("step"));
        var fixedStep = Render<NpNumberInput>(p => p.Add(x => x.AllowAnyStep, true).Add(x => x.Step, 0.25m));
        Assert.Equal("0.25", fixedStep.Find("input").GetAttribute("step"));

        // —— 步骤：右侧步进 ——
        await Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "per-page")
            .Add(x => x.Label, "每页条数")
            .Add(x => x.Value, 20m)
            .Add(x => x.Min, 5m)
            .Add(x => x.Max, 100m)
            .Add(x => x.Step, 5m)
            .Add(x => x.Help, "5–100，步长 5。"), "右侧步进");

        // —— 步骤：两侧加减 ——
        await Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "seats")
            .Add(x => x.Label, "名额")
            .Add(x => x.Value, 50m)
            .Add(x => x.Min, 0m)
            .Add(x => x.Max, 50m)
            .Add(x => x.Split, true), "两侧加减");

        // —— 步骤：带单位 ——
        await Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "posts-per-page")
            .Add(x => x.Label, "首页文章数")
            .Add(x => x.Value, 10m)
            .Add(x => x.Min, 1m)
            .Add(x => x.Max, 50m)
            .Add(x => x.Unit, "篇 / 页")
            .Add(x => x.Help, "1–50，默认 10。"), "带单位");

        // —— 步骤：小数与尺寸 ——
        await Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "ratio")
            .Add(x => x.Label, "缩放")
            .Add(x => x.Value, 1.25m)
            .Add(x => x.Step, 0.05m)
            .Add(x => x.Size, NpSize.Sm), "小数与尺寸");

        // —— 步骤：空值必填带错误 ——
        await Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "seats")
            .Add(x => x.Label, "名额")
            .Add(x => x.Required, true)
            .Add(x => x.Error, "必填。"), "空值必填带错误");

        // —— 步骤：禁用与只读 ——
        await Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "seats")
            .Add(x => x.Label, "名额")
            .Add(x => x.Value, 24m)
            .Add(x => x.Disabled, true)
            .Add(x => x.ReadOnly, true), "禁用与只读");
    }

    [Fact]
    public void 绑定值在change后回写()
    {
        // —— 步骤：输入框 ——
        string? text = "山海笔记";
        var input = Render<NpInput>(p => p
            .Add(x => x.Label, "站点名")
            .Bind(x => x.Value, text, v => text = v));
        input.Find("input").Change("山海笔记（新）");
        Assert.Equal("山海笔记（新）", text);

        // —— 步骤：多行文本 ——
        string? excerpt = "一段摘要";
        var textarea = Render<NpTextarea>(p => p
            .Add(x => x.Label, "摘要")
            .Bind(x => x.Value, excerpt, v => excerpt = v));
        textarea.Find("textarea").Change("改过的摘要");
        Assert.Equal("改过的摘要", excerpt);

        // —— 步骤：数字输入 ——
        decimal? number = 20m;
        var numeric = Render<NpNumberInput>(p => p
            .Add(x => x.Label, "每页条数")
            .Bind(x => x.Value, number, v => number = v));
        numeric.Find("input").Change("35");
        Assert.Equal(35m, number);
    }
}
