
namespace NetPress.UI.Tests;

/// <summary>反馈类组件（规范 C7、C12）：行内提示、轻提示与它的容器。</summary>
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
    public Task 行内提示带标题与操作() =>
        Snapshot<NpAlert>(p => p
            .Add(a => a.Tone, NpTone.Warning)
            .Add(a => a.Title, "图片比上限宽")
            .Add(a => a.Actions, "<button type=\"button\" class=\"np-btn np-btn--sm\">查看设置</button>")
            .AddChildContent("图片宽 4800，上传后会缩到 2560。"));

    [Fact]
    public Task 操作后出现的错误是role_alert() =>
        Snapshot<NpAlert>(p => p.Add(a => a.Tone, NpTone.Danger).Add(a => a.Alert, true).AddChildContent("别名已被别的文章用了。"));

    [Theory]
    [InlineData(NpTone.Success)]
    [InlineData(NpTone.Info)]
    [InlineData(NpTone.Warning)]
    [InlineData(NpTone.Danger)]
    public Task 轻提示的四种色调(NpTone tone) =>
        Snapshot<NpToast>(p => p.Add(t => t.Tone, tone).Add(t => t.Message, "已保存草稿"), tone.ToString());

    [Fact]
    public Task 轻提示带撤销链接() =>
        Snapshot<NpToast>(p => p
            .Add(t => t.Tone, NpTone.Success)
            .Add(t => t.Message, "「秋日登山装备清单」已移到回收站")
            .Add(t => t.ActionText, "撤销")
            .Add(t => t.ActionHref, "/admin/content/post/12/restore"));

    [Fact]
    public Task 轻提示的操作是按钮时交给脚本() =>
        Snapshot<NpToast>(p => p.Add(t => t.Message, "已复制链接").Add(t => t.ActionText, "查看"));

    [Fact]
    public Task 错误的轻提示常驻并带关闭() =>
        Snapshot<NpToast>(p => p
            .Add(t => t.Tone, NpTone.Danger)
            .Add(t => t.Message, "没有发布：没有权限")
            .Add(t => t.Detail, "已改为提交审核。"));

    [Fact]
    public Task 轻提示可以改自动消失的时间() =>
        Snapshot<NpToast>(p => p.Add(t => t.Tone, NpTone.Info).Add(t => t.Message, "已开始检查更新").Add(t => t.AutoCloseMs, 8000));

    [Fact]
    public Task 轻提示容器是空的aria_live区域() =>
        Snapshot<NpToastStack>();

    [Fact]
    public Task 轻提示容器里可以预先放提示() =>
        Snapshot<NpToastStack>(p => p.AddChildContent<NpToast>(t => t.Add(x => x.Tone, NpTone.Success).Add(x => x.Message, "已保存草稿")));
}
