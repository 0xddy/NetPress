namespace NetPress.UI.Tests;

/// <summary>字段壳、两种表单布局与设置行、校验汇总、保存条（规范 C2 / C3）：每个组件的几种样子合成一个场景。</summary>
public sealed class FieldTests : ComponentTest
{
    [Fact]
    public async Task 字段壳()
    {
        // —— 步骤：标签 + 说明 + 控件 ——
        await Snapshot<NpField>(p => p
            .Add(x => x.For, "color")
            .Add(x => x.Label, "主色")
            .Add(x => x.Help, "主题默认 #2F5D50。")
            .AddChildContent("<input class=\"np-input\" id=\"color\" value=\"#2F5D50\">"), "基本");

        // —— 步骤：没有控件 id 时标签是 span ——
        await Snapshot<NpField>(p => p
            .Add(x => x.Label, "特色图")
            .Add(x => x.Required, true)
            .AddChildContent("<div class=\"np-media-field\"></div>"), "没有控件id");

        // —— 步骤：带错误与字数 ——
        await Snapshot<NpField>(p => p
            .Add(x => x.For, "seo")
            .Add(x => x.Label, "SEO 标题")
            .Add(x => x.Help, "留空用文章标题。")
            .Add(x => x.Error, "超出 4 个字，搜索结果会截断。")
            .Add(x => x.Counter, "64 / 60")
            .Add(x => x.CounterOver, true)
            .AddChildContent("<input class=\"np-input\" id=\"seo\">"), "带错误与字数");
    }

    [Fact]
    public async Task 表单布局与设置行()
    {
        // —— 步骤：上标签表单 ——
        await Snapshot<NpFields>(p => p.AddChildContent<NpInput>(c => c
            .Add(x => x.Name, "name")
            .Add(x => x.Label, "名称")
            .Add(x => x.Required, true)
            .Add(x => x.Value, "同步脚本")), "上标签表单");

        // —— 步骤：左标签设置表 ——
        await Snapshot<NpSettings>(p => p.AddChildContent(
            "<div class=\"np-settings__row\"></div>"), "左标签设置表");

        // —— 步骤：设置行 ——
        await Snapshot<NpSettingsRow>(p => p
            .Add(x => x.For, "site-url")
            .Add(x => x.Label, "主域名地址")
            .Add(x => x.Required, true)
            .Add(x => x.Help, "带 https:// 的完整地址。")
            .AddChildContent("<input class=\"np-input\" id=\"site-url\" value=\"https://shanhai.example.com\">"), "设置行");

        // —— 步骤：设置行带错误且标签不关联控件 ——
        await Snapshot<NpSettingsRow>(p => p
            .Add(x => x.Label, "语言")
            .Add(x => x.Error, "这个语言包还没装。")
            .AddChildContent("<select class=\"np-select\"></select>"), "设置行带错误");
    }

    [Fact]
    public async Task 校验汇总()
    {
        // —— 步骤：为空不渲染 ——
        await Snapshot<NpErrorSummary>(name: "为空不渲染");

        // —— 步骤：带字段锚点 ——
        await Snapshot<NpErrorSummary>(p => p
            .Add(x => x.Errors, ["登录名「zhou」已被占用", "密码至少 8 位"])
            .Add(x => x.Anchors, ["login", "password"]), "带锚点");

        // —— 步骤：没有字段名时只列文字 ——
        await Snapshot<NpErrorSummary>(p => p
            .Add(x => x.Errors, ["结束时间（11-08 08:30）早于开始时间（11-08 09:00）。"])
            .Add(x => x.Title, "没有保存：活动日历拒绝了这次修改"), "没有字段名");
    }

    [Fact]
    public async Task 保存条()
    {
        // —— 步骤：刚打开 ——
        await Snapshot<NpSaveBar>(p => p.Add(x => x.SavedAt, "17:01").Add(x => x.CanSave, false), "刚打开");

        // —— 步骤：有未保存的改动 ——
        await Snapshot<NpSaveBar>(p => p
            .Add(x => x.Dirty, true)
            .Add(x => x.SavedAt, "10-21 16:48")
            .Add(x => x.CancelHref, "/admin/settings/general")
            .Add(x => x.SaveLabel, "保存设置"), "有未保存的改动");

        // —— 步骤：正在保存 ——
        await Snapshot<NpSaveBar>(p => p
            .Add(x => x.Dirty, true)
            .Add(x => x.Saving, true)
            .Add(x => x.CancelHref, "/admin/settings/general")
            .Add(x => x.SaveLabel, "保存设置"), "正在保存");

        // —— 步骤：失败 ——
        await Snapshot<NpSaveBar>(p => p
            .Add(x => x.Dirty, true)
            .Add(x => x.Error, "没有保存：网络中断，改动还在。")
            .Add(x => x.CancelHref, "/admin/settings/general")
            .Add(x => x.Static, true), "失败");

        // —— 步骤：不粘底 ——
        await Snapshot<NpSaveBar>(p => p.Add(x => x.Static, true).Add(x => x.Dirty, true), "不粘底");
    }
}
