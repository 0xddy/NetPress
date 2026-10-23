using Bunit;

namespace NetPress.UI.Tests;

/// <summary>输入框、多行文本、数字输入（规范 C2 与 admin.css 13a）：状态、尺寸、变体与 @@bind-Value。</summary>
public sealed class InputTests : ComponentTest
{
    [Fact]
    public Task 空() =>
        Snapshot<NpInput>(p => p.Add(x => x.Name, "site-title").Add(x => x.Label, "站点名").Add(x => x.Placeholder, "例如：山海笔记"));

    [Fact]
    public Task 填值() =>
        Snapshot<NpInput>(p => p.Add(x => x.Name, "site-title").Add(x => x.Label, "站点名").Add(x => x.Value, "山海笔记"));

    [Fact]
    public Task 必填() =>
        Snapshot<NpInput>(p => p.Add(x => x.Name, "email").Add(x => x.Label, "邮箱").Add(x => x.Type, "email").Add(x => x.Required, true));

    [Fact]
    public Task 带说明() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "slug")
            .Add(x => x.Label, "永久链接")
            .Add(x => x.Value, "autumn-hiking-gear")
            .Add(x => x.Help, "小写字母、数字和连字符。改后旧地址自动跳转。"));

    [Fact]
    public Task 错误() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "email")
            .Add(x => x.Label, "邮箱")
            .Add(x => x.Required, true)
            .Add(x => x.Value, "zhou@example")
            .Add(x => x.Error, "邮箱格式不对。"));

    [Fact]
    public Task 错误与说明都有时aria_describedby指两个id() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Id, "login")
            .Add(x => x.Label, "登录名")
            .Add(x => x.Value, "zhou")
            .Add(x => x.Help, "小写字母和数字。")
            .Add(x => x.Error, "登录名已被占用。"));

    [Fact]
    public Task 禁用() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "source")
            .Add(x => x.Label, "安装来源")
            .Add(x => x.Value, "nuget.org")
            .Add(x => x.Disabled, true)
            .Add(x => x.Help, "不可变部署下不能改。"));

    [Fact]
    public Task 只读() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "login")
            .Add(x => x.Label, "登录名")
            .Add(x => x.Value, "zhou")
            .Add(x => x.ReadOnly, true)
            .Add(x => x.Help, "创建后不能改。"));

    [Theory]
    [InlineData(NpSize.Sm)]
    [InlineData(NpSize.Md)]
    [InlineData(NpSize.Lg)]
    public Task 尺寸(NpSize size) =>
        Snapshot<NpInput>(p => p.Add(x => x.Name, "q").Add(x => x.Label, "搜索").Add(x => x.Size, size), size.ToString());

    [Fact]
    public Task 可清除() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "place")
            .Add(x => x.Label, "集合地点")
            .Add(x => x.Value, "太白山汤峪游客中心")
            .Add(x => x.Clearable, true));

    [Fact]
    public Task 搜索框带前置图标与清除() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "q")
            .Add(x => x.Label, "搜索评论")
            .Add(x => x.Type, "search")
            .Add(x => x.Icon, "search")
            .Add(x => x.Value, "快门速度")
            .Add(x => x.Clearable, true));

    [Fact]
    public Task 显示密码() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "password")
            .Add(x => x.Label, "新密码")
            .Add(x => x.Type, "password")
            .Add(x => x.ShowPassword, true)
            .Add(x => x.Help, "至少 8 位。"));

    [Fact]
    public Task 清除与显示密码一起时右侧留两个按钮的位置() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "password")
            .Add(x => x.Label, "新密码")
            .Add(x => x.Type, "password")
            .Add(x => x.ShowPassword, true)
            .Add(x => x.Clearable, true));

    [Fact]
    public Task 字数统计() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "seo-title")
            .Add(x => x.Label, "SEO 标题")
            .Add(x => x.Value, "秋日登山装备清单")
            .Add(x => x.MaxLength, 60)
            .Add(x => x.ShowCount, true));

    [Fact]
    public Task 字数超限() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "seo-title")
            .Add(x => x.Label, "SEO 标题")
            .Add(x => x.Value, "秋日登山装备清单：从秦岭到川西")
            .Add(x => x.MaxLength, 10)
            .Add(x => x.ShowCount, true)
            .Add(x => x.Error, "超出 5 个字，搜索结果会截断。"));

    [Fact]
    public Task 前后缀() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "per-page")
            .Add(x => x.Label, "上限")
            .Add(x => x.Type, "number")
            .Add(x => x.Value, "20")
            .Add(x => x.Prefix, "最多")
            .Add(x => x.Suffix, "篇 / 页"));

    [Fact]
    public Task 标题输入() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "title")
            .Add(x => x.Label, "标题")
            .Add(x => x.Value, "秋日登山装备清单")
            .Add(x => x.Title, true)
            .Add(x => x.AutoFocus, true));

    [Fact]
    public Task 等宽只读() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Name, "token")
            .Add(x => x.Label, "令牌")
            .Add(x => x.Value, "np_9f3k2xqz7h1m4c8v")
            .Add(x => x.Mono, true)
            .Add(x => x.ReadOnly, true));

    [Fact]
    public Task 透传属性到控件() =>
        Snapshot<NpInput>(p => p
            .Add(x => x.Id, "slug")
            .Add(x => x.Label, "永久链接")
            .AddUnmatched("data-np-slug-from", "title")
            .AddUnmatched("aria-keyshortcuts", "Alt+S"));

    [Fact]
    public void 绑定值在change后回写()
    {
        string? value = "山海笔记";
        var cut = Render<NpInput>(p => p
            .Add(x => x.Label, "站点名")
            .Bind(x => x.Value, value, v => value = v));

        cut.Find("input").Change("山海笔记（新）");

        Assert.Equal("山海笔记（新）", value);
    }

    [Fact]
    public Task 多行文本() =>
        Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "excerpt")
            .Add(x => x.Label, "摘要")
            .Add(x => x.Value, "十月的秦岭已经入秋。")
            .Add(x => x.Help, "留空取正文第一段。"));

    [Fact]
    public Task 多行文本自动长高带字数() =>
        Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "excerpt")
            .Add(x => x.Label, "摘要")
            .Add(x => x.Value, "十月的秦岭已经入秋。")
            .Add(x => x.AutoSize, true)
            .Add(x => x.MaxLength, 300)
            .Add(x => x.ShowCount, true)
            .Add(x => x.Help, "留空取正文第一段。"));

    [Fact]
    public Task 多行文本等宽() =>
        Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "robots")
            .Add(x => x.Label, "robots 附加规则")
            .Add(x => x.Value, "User-agent: *")
            .Add(x => x.Mono, true)
            .Add(x => x.Rows, 4));

    [Fact]
    public Task 多行文本错误与禁用() =>
        Snapshot<NpTextarea>(p => p
            .Add(x => x.Name, "excerpt")
            .Add(x => x.Label, "摘要")
            .Add(x => x.Required, true)
            .Add(x => x.Disabled, true)
            .Add(x => x.Error, "必填。"));

    [Fact]
    public void 多行文本绑定值在change后回写()
    {
        string? value = "一段摘要";
        var cut = Render<NpTextarea>(p => p
            .Add(x => x.Label, "摘要")
            .Bind(x => x.Value, value, v => value = v));

        cut.Find("textarea").Change("改过的摘要");

        Assert.Equal("改过的摘要", value);
    }

    [Fact]
    public Task 数字右侧步进() =>
        Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "per-page")
            .Add(x => x.Label, "每页条数")
            .Add(x => x.Value, 20m)
            .Add(x => x.Min, 5m)
            .Add(x => x.Max, 100m)
            .Add(x => x.Step, 5m)
            .Add(x => x.Help, "5–100，步长 5。"));

    [Fact]
    public Task 数字两侧加减() =>
        Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "seats")
            .Add(x => x.Label, "名额")
            .Add(x => x.Value, 50m)
            .Add(x => x.Min, 0m)
            .Add(x => x.Max, 50m)
            .Add(x => x.Split, true));

    [Fact]
    public Task 数字带单位() =>
        Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "posts-per-page")
            .Add(x => x.Label, "首页文章数")
            .Add(x => x.Value, 10m)
            .Add(x => x.Min, 1m)
            .Add(x => x.Max, 50m)
            .Add(x => x.Unit, "篇 / 页")
            .Add(x => x.Help, "1–50，默认 10。"));

    [Fact]
    public Task 数字小数与尺寸() =>
        Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "ratio")
            .Add(x => x.Label, "缩放")
            .Add(x => x.Value, 1.25m)
            .Add(x => x.Step, 0.05m)
            .Add(x => x.Size, NpSize.Sm));

    [Fact]
    public Task 数字空值必填带错误() =>
        Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "seats")
            .Add(x => x.Label, "名额")
            .Add(x => x.Required, true)
            .Add(x => x.Error, "必填。"));

    [Fact]
    public Task 数字禁用与只读() =>
        Snapshot<NpNumberInput>(p => p
            .Add(x => x.Name, "seats")
            .Add(x => x.Label, "名额")
            .Add(x => x.Value, 24m)
            .Add(x => x.Disabled, true)
            .Add(x => x.ReadOnly, true));

    [Fact]
    public void 数字绑定值在change后回写()
    {
        decimal? value = 20m;
        var cut = Render<NpNumberInput>(p => p
            .Add(x => x.Label, "每页条数")
            .Bind(x => x.Value, value, v => value = v));

        cut.Find("input").Change("35");

        Assert.Equal(35m, value);
    }
}
