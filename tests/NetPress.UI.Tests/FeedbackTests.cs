namespace NetPress.UI.Tests;

/// <summary>反馈类组件（规范 C7、C12）：行内提示与轻提示的色调各一张快照；行内提示的标题 / 操作 / role=alert、轻提示的操作与关闭、轻提示容器各合成一个场景。</summary>
public sealed class FeedbackTests : ComponentTest
{
    [Theory]
    [InlineData(NpTone.Info)]
    [InlineData(NpTone.Success)]
    [InlineData(NpTone.Warning)]
    [InlineData(NpTone.Danger)]
    public Task 行内提示的四种色调(NpTone tone) =>
        Snapshot<NpAlert>(p => p.Add(a => a.Tone, tone).AddChildContent("改后旧地址自动跳转。"), tone.ToString());

    [Fact]
    public async Task 行内提示的标题操作与alert()
    {
        // —— 步骤：带标题与操作 ——
        await Snapshot<NpAlert>(p => p
            .Add(a => a.Tone, NpTone.Warning)
            .Add(a => a.Title, "图片比上限宽")
            .Add(a => a.Actions, "<button type=\"button\" class=\"np-btn np-btn--sm\">查看设置</button>")
            .AddChildContent("图片宽 4800，上传后会缩到 2560。"), "带标题与操作");

        // —— 步骤：操作后出现的错误是 role=alert ——
        await Snapshot<NpAlert>(p => p.Add(a => a.Tone, NpTone.Danger).Add(a => a.Alert, true).AddChildContent("别名已被别的文章用了。"), "role_alert");
    }

    [Theory]
    [InlineData(NpTone.Success)]
    [InlineData(NpTone.Info)]
    [InlineData(NpTone.Warning)]
    [InlineData(NpTone.Danger)]
    public Task 轻提示的四种色调(NpTone tone) =>
        Snapshot<NpToast>(p => p.Add(t => t.Tone, tone).Add(t => t.Message, "已保存草稿"), tone.ToString());

    [Fact]
    public async Task 轻提示的操作与关闭()
    {
        // —— 步骤：带撤销链接 ——
        await Snapshot<NpToast>(p => p
            .Add(t => t.Tone, NpTone.Success)
            .Add(t => t.Message, "「秋日登山装备清单」已移到回收站")
            .Add(t => t.ActionText, "撤销")
            .Add(t => t.ActionHref, "/admin/content/post/12/restore"), "撤销链接");

        // —— 步骤：操作是按钮时交给脚本 ——
        await Snapshot<NpToast>(p => p.Add(t => t.Message, "已复制链接").Add(t => t.ActionText, "查看"), "操作是按钮");

        // —— 步骤：错误的轻提示常驻并带关闭 ——
        await Snapshot<NpToast>(p => p
            .Add(t => t.Tone, NpTone.Danger)
            .Add(t => t.Message, "没有发布：没有权限")
            .Add(t => t.Detail, "已改为提交审核。"), "错误常驻");

        // —— 步骤：可以改自动消失的时间 ——
        await Snapshot<NpToast>(p => p.Add(t => t.Tone, NpTone.Info).Add(t => t.Message, "已开始检查更新").Add(t => t.AutoCloseMs, 8000), "自动消失时间");
    }

    [Fact]
    public async Task 轻提示容器()
    {
        // —— 步骤：空的 aria-live 区域 ——
        await Snapshot<NpToastStack>(name: "空");

        // —— 步骤：里面可以预先放提示 ——
        await Snapshot<NpToastStack>(p => p.AddChildContent<NpToast>(t => t.Add(x => x.Tone, NpTone.Success).Add(x => x.Message, "已保存草稿")), "预先放提示");
    }
}
