using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using NetPress.Blocks;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>一个带后台页面的插件：登记一级菜单（含子项）、挂在「设置」下的子项、一条命令、一个 JS 应用页、一个区块；两个 Razor 组件页面，一个在 /admin 下（应被路由），一个不在（应被拒）。</summary>
public sealed class AcmePlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Admin.Menu.Add("acme", "Acme 日历", null, icon: "calendar", group: AdminMenuGroups.Content, order: 50, capability: Capabilities.Content("post", Capabilities.Edit));
        shell.Admin.Menu.AddChild("acme", "acme:calendar", "日历", "/admin/acme/calendar");
        shell.Admin.Menu.AddChild("acme", "acme:signups", "报名", "/admin/acme/signups", capability: Capabilities.SiteSettings);
        // 声明式设置页：菜单「设置 → Acme」由它自动生成（第 1 周这里是手工登记的菜单子项）
        shell.Admin.Settings.Add("acme", page => page
            .Title("Acme")
            .Description("Acme 日历的接入设置。")
            .Fields(f => f
                .Text("apiKey", "API 密钥", required: true, maxLength: 100)
                .Integer("limit", "上限", min: 0)
                .Text("note", "备注")));
        shell.Admin.Menu.AddChild(AdminMenuIds.ContentType("post"), "post:acme", "Acme 扩展", "/admin/content/post/acme");
        shell.Admin.Commands.Add("acme:export", "导出日历", "/admin/acme/export", icon: "download", capability: Capabilities.Content("post", Capabilities.Edit));

        // JS 应用页：后台只出外壳、标题与挂载点，页面本体是插件 wwwroot 下的 ES 模块
        shell.Admin.Pages.Module("/admin/acme/board", "看板", "admin/board.js", style: "admin/board.css", capability: Capabilities.SiteSettings);

        // 区块：一个插件区块，属性按声明顺序（event → showMap），编辑模块在插件 wwwroot 下
        shell.Blocks.Add("acme/event-card", b => b
            .Title("活动卡片")
            .Category(BlockCategories.Widgets)
            .Icon("calendar")
            .Attribute(BlockAttributeDefinition.Ref("event", "content:event", "活动"))
            .Attribute(BlockAttributeDefinition.Boolean("showMap", "显示地图"))
            .Supports(new BlockSupports { Align = ["wide", "full"], BackgroundColor = true, Anchor = true })
            .Editor("admin/event-card.js", "admin/event-card.css"));

        // 文章列表：一个计算列、一个开关式筛选、一个批量操作（不写任何 Razor）
        shell.Admin.Lists.For("post", list => list
            .Computed("words", "字数", static context => ValueTask.FromResult<string?>(context.Content.Title.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)), AdminAlign.End)
            .Filter("gear", "装备相关", static (query, _) => query with { Search = "装备" })
            .BulkAction("acme-tag", "标记为 Acme", static context => Task.FromResult(new AdminBulkResult(context.Ids.Count, 0, $"已标记 {context.Ids.Count} 项")), capability: Capabilities.Content("post", Capabilities.Edit)));
    }
}

/// <summary>插件的后台页面：继承 <see cref="AdminPage"/>（要求登录），路由在 /admin 下。</summary>
[Route("/admin/acme/calendar")]
public sealed class AcmeCalendarPage : AdminPage
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "h1");
        builder.AddAttribute(1, "class", "np-h1");
        builder.AddContent(2, "Acme 日历页");
        builder.CloseElement();
        builder.OpenElement(3, "p");
        builder.AddAttribute(4, "data-acme-user", Admin.UserId?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.AddContent(5, "来自插件程序集");
        builder.CloseElement();
    }
}

/// <summary>路由不在 /admin 下的插件页面：不得被映射（否则插件能接管前台路径）。</summary>
[Route("/acme/outside")]
public sealed class AcmeOutsidePage : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "h1");
        builder.AddContent(1, "不该出现");
        builder.CloseElement();
    }
}
