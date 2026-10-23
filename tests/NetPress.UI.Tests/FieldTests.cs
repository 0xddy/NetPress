namespace NetPress.UI.Tests;

/// <summary>字段壳、两种表单布局、校验汇总与保存条（规范 C2 / C3）。</summary>
public sealed class FieldTests : ComponentTest
{
    [Fact]
    public Task 字段壳() =>
        Snapshot<NpField>(p => p
            .Add(x => x.For, "color")
            .Add(x => x.Label, "主色")
            .Add(x => x.Help, "主题默认 #2F5D50。")
            .AddChildContent("<input class=\"np-input\" id=\"color\" value=\"#2F5D50\">"));

    [Fact]
    public Task 字段壳没有控件id时标签是span() =>
        Snapshot<NpField>(p => p
            .Add(x => x.Label, "特色图")
            .Add(x => x.Required, true)
            .AddChildContent("<div class=\"np-media-field\"></div>"));

    [Fact]
    public Task 字段壳带错误与字数() =>
        Snapshot<NpField>(p => p
            .Add(x => x.For, "seo")
            .Add(x => x.Label, "SEO 标题")
            .Add(x => x.Help, "留空用文章标题。")
            .Add(x => x.Error, "超出 4 个字，搜索结果会截断。")
            .Add(x => x.Counter, "64 / 60")
            .Add(x => x.CounterOver, true)
            .AddChildContent("<input class=\"np-input\" id=\"seo\">"));

    [Fact]
    public Task 上标签表单() =>
        Snapshot<NpFields>(p => p.AddChildContent<NpInput>(c => c
            .Add(x => x.Name, "name")
            .Add(x => x.Label, "名称")
            .Add(x => x.Required, true)
            .Add(x => x.Value, "同步脚本")));

    [Fact]
    public Task 左标签设置表() =>
        Snapshot<NpSettings>(p => p.AddChildContent(
            "<div class=\"np-settings__row\"></div>"));

    [Fact]
    public Task 设置行() =>
        Snapshot<NpSettingsRow>(p => p
            .Add(x => x.For, "site-url")
            .Add(x => x.Label, "主域名地址")
            .Add(x => x.Required, true)
            .Add(x => x.Help, "带 https:// 的完整地址。")
            .AddChildContent("<input class=\"np-input\" id=\"site-url\" value=\"https://shanhai.example.com\">"));

    [Fact]
    public Task 设置行带错误且标签不关联控件() =>
        Snapshot<NpSettingsRow>(p => p
            .Add(x => x.Label, "语言")
            .Add(x => x.Error, "这个语言包还没装。")
            .AddChildContent("<select class=\"np-select\"></select>"));

    [Fact]
    public Task 汇总为空不渲染() =>
        Snapshot<NpErrorSummary>();

    [Fact]
    public Task 汇总() =>
        Snapshot<NpErrorSummary>(p => p
            .Add(x => x.Errors, ["登录名「zhou」已被占用", "密码至少 8 位"])
            .Add(x => x.Anchors, ["login", "password"]));

    [Fact]
    public Task 汇总没有字段名时只列文字() =>
        Snapshot<NpErrorSummary>(p => p
            .Add(x => x.Errors, ["结束时间（11-08 08:30）早于开始时间（11-08 09:00）。"])
            .Add(x => x.Title, "没有保存：活动日历拒绝了这次修改"));

    [Fact]
    public Task 保存条刚打开() =>
        Snapshot<NpSaveBar>(p => p.Add(x => x.SavedAt, "17:01").Add(x => x.CanSave, false));

    [Fact]
    public Task 保存条有未保存的改动() =>
        Snapshot<NpSaveBar>(p => p
            .Add(x => x.Dirty, true)
            .Add(x => x.SavedAt, "10-21 16:48")
            .Add(x => x.CancelHref, "/admin/settings/general")
            .Add(x => x.SaveLabel, "保存设置"));

    [Fact]
    public Task 保存条正在保存() =>
        Snapshot<NpSaveBar>(p => p
            .Add(x => x.Dirty, true)
            .Add(x => x.Saving, true)
            .Add(x => x.CancelHref, "/admin/settings/general")
            .Add(x => x.SaveLabel, "保存设置"));

    [Fact]
    public Task 保存条失败() =>
        Snapshot<NpSaveBar>(p => p
            .Add(x => x.Dirty, true)
            .Add(x => x.Error, "没有保存：网络中断，改动还在。")
            .Add(x => x.CancelHref, "/admin/settings/general")
            .Add(x => x.Static, true));

    [Fact]
    public Task 保存条不粘底() =>
        Snapshot<NpSaveBar>(p => p.Add(x => x.Static, true).Add(x => x.Dirty, true));
}
