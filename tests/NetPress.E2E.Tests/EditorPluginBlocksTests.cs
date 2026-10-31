using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 插件区块可插入、可配置、可预览（38 验收二）：Events 包里带着编辑模块与契约程序集；装上 Events 示例插件后，编辑器里能插它的两个区块——
/// 零 JS 的「活动卡片」（属性 schema 自动生成检查器 + 服务端预览）与带 JS 编辑模块的「近期活动」
/// （动态 import 后 edit / inspector / toolbar 三个插槽都由插件自己画）——改属性画布与正文 JSON 跟着变，
/// 发布后前台由插件的 C# 渲染器输出。
/// </summary>
/// <remarks>
/// 一条用例从头走到尾（装一次插件要重建两回站点运行时，拆成两条不值）。它改了全局状态（内容类型、后台菜单、区块表），
/// 所以结尾 try/finally 里停用再卸载，断言中途失败也照样恢复。
/// 43 起检查器在右侧设置栏的「区块」标签里，区块工具栏是 <c>.npe-wbt</c>；正文没有隐藏字段了，属性落地改从 REST 看。
/// </remarks>
/// <param name="host">夹具。</param>
public sealed class EditorPluginBlocksTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>编辑模块请求的匹配式（装上后它的地址是 <c>/_plugins/{id}/{version}/admin/upcoming-block.js</c>）。</summary>
    private const string EditorModuleGlob = "**/admin/upcoming-block.js";

    [Fact]
    public async Task Events包里带着编辑模块与契约程序集_插件区块可插入可配置可预览并在前台渲染()
    {
        Ready();

        // —— 步骤：Events 包里带着编辑模块与契约程序集 ——
        var entries = EventsPluginPackage.Entries();
        Assert.Contains(EventsPluginPackage.EditorModuleEntry, entries, StringComparer.Ordinal);
        Assert.Contains("lib/net10.0/NetPress.Samples.Events.dll", entries, StringComparer.Ordinal);
        Assert.Contains("lib/net10.0/NetPress.Samples.Events.Contracts.dll", entries, StringComparer.Ordinal);

        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);

        // —— 步骤：装上 Events 后，编辑器里插两个插件区块、改属性、发布到前台 ——
        await InstallEventsAsync(page);
        try
        {
            await OpenBlockEditorAsync(page);
            await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
            var inspector = page.Locator(".npe-block-tab");
            var toolbar = page.Locator(".npe-wbt[role=toolbar]");

            await InsertEventCardAsync(page, inspector);
            await InsertUpcomingAsync(page, inspector, toolbar);
            await PublishAndCheckFrontAsync(page);
        }
        finally
        {
            await UninstallEventsAsync(page);
        }
    }

    /// <summary>零 JS 的「活动卡片」：插件视图 + 服务端预览的空态 + 自动生成的 ref / 开关控件。</summary>
    private static async Task InsertEventCardAsync(IPage page, ILocator inspector)
    {
        await InsertAsync(page, "活动卡片");

        // 没有编辑模块 → 直接是服务端预览态；左上角有「名字 · 插件」的小标（核心区块没有）
        var card = page.Locator($".npe-plugin[data-block='{EventsPluginPackage.EventCardBlock}']");
        await Assertions.Expect(card).ToHaveAttributeAsync("data-state", "preview");
        await Assertions.Expect(card.Locator(".npe-plugin__tag")).ToHaveTextAsync("活动卡片 · 插件");
        await Assertions.Expect(card.Locator(".npe-plugin__tag")).ToBeHiddenAsync();

        // 没选活动 → 渲染器什么都不输出 → 预览框的空态提示
        await Assertions.Expect(card.Locator(".npe-preview--empty")).ToContainTextAsync("活动卡片还没有内容");

        // 设置栏「区块」：属性 schema 自动生成的两个控件（ref「活动」与 boolean「显示地图」），不写一行 JS
        await OpenBlockTabAsync(page);
        await Assertions.Expect(inspector.Locator(".npe-block-card__title")).ToHaveTextAsync("活动卡片");
        await Assertions.Expect(inspector.Locator("span.np-label:text-is('活动')")).ToHaveCountAsync(1);
        var pick = inspector.Locator(".npe-pick");
        await Assertions.Expect(pick.Locator(".npe-pick__name")).ToHaveTextAsync("没有选");

        // ref 控件的搜索框：点「选择」展开（有 apiBase 才是搜索框，退化态是个 ID 输入框）
        await pick.Locator("button:text-is('选择')").ClickAsync();
        var search = inspector.Locator(".npe-ref input[aria-label='搜索活动']");
        await Assertions.Expect(search).ToBeFocusedAsync();
        await search.PressAsync("Escape");
        await Assertions.Expect(search).ToHaveCountAsync(0);

        // 开关：打开「显示地图」→ 正文 JSON 里 showMap 为 true（缺省值会被省略，所以出现即生效）
        var showMap = inspector.Locator(".np-switch:has(input[id$='-showMap'])");
        await Assertions.Expect(showMap.Locator(".np-switch__text")).ToHaveTextAsync("显示地图");
        // 开关的 input 是盖在轨道下面的透明方块（np-switch），点轨道才是用户的点法
        await showMap.Locator(".np-switch__track").ClickAsync();
        await Assertions.Expect(showMap.Locator("input")).ToBeCheckedAsync();
        await ExpectBodyAsync(page, "\"showMap\":true");
    }

    /// <summary>带 JS 编辑模块的「近期活动」：loading → module、模块自己画的 edit / toolbar / inspector。</summary>
    private static async Task InsertUpcomingAsync(IPage page, ILocator inspector, ILocator toolbar)
    {
        // 把模块的请求压慢一点，loading 态才看得见（不拦就可能一帧之内已经是 module）
        await page.RouteAsync(EditorModuleGlob, async route =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1200));
            await route.ContinueAsync();
        });

        var upcoming = page.Locator($".npe-plugin[data-block='{EventsPluginPackage.UpcomingBlock}']");
        try
        {
            await InsertAsync(page, "近期活动");
            await Assertions.Expect(upcoming).ToHaveAttributeAsync("data-state", "loading");
            await Assertions.Expect(upcoming).ToContainTextAsync("正在加载编辑模块");
            await Assertions.Expect(upcoming).ToHaveAttributeAsync("data-state", "module");
        }
        finally
        {
            await page.UnrouteAsync(EditorModuleGlob);
        }

        // 模块的 edit()：自己的外框与标题小字，里面嵌服务端预览
        var shell = upcoming.Locator(".ev-up");
        await ExpectVisibleAsync(shell);
        await Assertions.Expect(shell.Locator(".ev-up__title")).ToHaveTextAsync("近期活动");

        // 模块的 toolbar()：挂在区块工具栏「区块自己那一段」里，一个按下态跟着属性走的开关（showVenue 缺省为真）
        await Assertions.Expect(page.Locator(".npe-wbt__switcher button, button.npe-wbt__switcher-static"))
            .ToHaveAttributeAsync("aria-label", new Regex("^近期活动"));
        var venue = toolbar.Locator(".npe-wbt__slot button[aria-label=显示地点]");
        await Assertions.Expect(venue).ToHaveAttributeAsync("aria-pressed", "true");
        await venue.ClickAsync();
        await Assertions.Expect(venue).ToHaveAttributeAsync("aria-pressed", "false");

        // 模块的 inspector()：整组自己画（autoInspector 关掉），一个面板三个控件
        await OpenBlockTabAsync(page);
        var module = inspector.Locator(".npe-insp__module");
        await Assertions.Expect(module.Locator("summary")).ToContainTextAsync("近期活动");
        await Assertions.Expect(module.Locator(".np-field")).ToHaveCountAsync(3);
        await Assertions.Expect(module.Locator("input[id$='-showVenue']")).Not.ToBeCheckedAsync();

        // 改标题 → 画布里模块自己画的小字跟着变（属性是一条线：控件 → 节点 → edit()）
        var heading = module.Locator("input[id$='-heading']");
        await heading.FillAsync("本月活动");
        await heading.DispatchEventAsync("input");
        await Assertions.Expect(shell.Locator(".ev-up__title")).ToHaveTextAsync("本月活动");
        await ExpectBodyAsync(page, "\"showVenue\":false");
    }

    /// <summary>发布 → 前台由插件的 C# 渲染器输出。</summary>
    private static async Task PublishAndCheckFrontAsync(IPage page)
    {
        await FillTitleAsync(page, "E2E 插件区块 " + Guid.NewGuid().ToString("N")[..6]);
        await PublishAsync(page);
        var permalink = await PermalinkAsync(page, ContentIdOf(page.Url));

        var front = await page.Context.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        await front.GotoAsync(permalink);
        var main = front.Locator("main");

        // 站里没有活动：「近期活动」输出空态那一段（有活动时才是 .ev-upcoming 的列表）
        await Assertions.Expect(main.Locator(".ev-upcoming__empty")).ToHaveTextAsync("近期没有活动。");

        // 活动卡片没选活动 → 渲染器返回空，前台一个字都不出
        await Assertions.Expect(main.Locator(".ev-card")).ToHaveCountAsync(0);
        await front.CloseAsync();
    }

    /// <summary>右侧设置栏的「区块」标签。</summary>
    private static async Task<ILocator> OpenBlockTabAsync(IPage page)
    {
        await page.Locator(".npe-sidebar__tabs [role=tab]", new PageLocatorOptions { HasText = "区块" }).ClickAsync();
        var panel = page.Locator(".npe-block-tab");
        await ExpectVisibleAsync(panel);
        return panel;
    }

    /// <summary>从顶栏的插入器搜一个区块并插进去，插完关掉面板把焦点还给画布。</summary>
    private static async Task InsertAsync(IPage page, string name)
    {
        await page.ClickAsync(".npe-header__inserter-toggle");
        var panel = page.Locator(".npe-ins");
        await Assertions.Expect(panel.Locator(".npe-ins-search__input")).ToBeFocusedAsync();
        // 搜索框是受控输入：一次填进去（同输入法一次上字），别一个字一个字敲
        await panel.Locator(".npe-ins-search__input").FillAsync(name);
        await panel.Locator(".npe-ins-item", new LocatorLocatorOptions { HasText = name }).First.ClickAsync();
        // 关掉面板：焦点回画布，区块工具栏跟着出来（它只在焦点在画布里时画）
        await panel.Locator("button[aria-label='关闭区块插入器']").ClickAsync();
        await Assertions.Expect(panel).ToHaveCountAsync(0);
    }

    /// <summary>保存一次草稿，再从 REST 读回正文（新外壳没有隐藏字段），里面应有这一段。</summary>
    private static async Task ExpectBodyAsync(IPage page, string fragment)
    {
        await SaveDraftAsync(page);
        Assert.Contains(fragment, await FetchBodyAsync(page, ContentIdOf(page.Url)), StringComparison.Ordinal);
    }

    /// <summary>上传 Events 的包、装完即启用（迁移在启用时跑，建插件自己的表）。</summary>
    private static async Task InstallEventsAsync(IPage page)
    {
        await page.GotoAsync("/admin/plugins/add?tab=upload");
        var form = page.Locator("#np-install-upload");
        await ExpectVisibleAsync(form);
        await page.SetInputFilesAsync("#np-install-file", new FilePayload
        {
            Name = $"{EventsPluginPackage.Id}.{EventsPluginPackage.Version}.nupkg",
            MimeType = "application/octet-stream",
            Buffer = EventsPluginPackage.Build(),
        });

        // 装完启用：开；查漏洞库：关（离线跑）
        await form.Locator("input[name=enable]").CheckAsync();
        await form.Locator("input[name=audit]").UncheckAsync();
        await form.Locator("button[type=submit]").ClickAsync();

        var done = page.Locator("#np-install-done");
        await ExpectVisibleAsync(done);
        await Assertions.Expect(done).ToContainTextAsync("已安装");
        await Assertions.Expect(done).ToContainTextAsync(EventsPluginPackage.Id);
        await Assertions.Expect(done).ToContainTextAsync("已生效");
    }

    /// <summary>收尾：停用再卸载（连数据一起删），把站点还回装插件之前的样子。</summary>
    private static async Task UninstallEventsAsync(IPage page)
    {
        await page.GotoAsync("/admin/plugins");
        var row = page.Locator($"tbody tr[data-plugin='{EventsPluginPackage.Id}']").First;
        await ExpectVisibleAsync(row);
        var disable = row.Locator($"button[value='disable:{EventsPluginPackage.Id}']");
        if (await disable.CountAsync() > 0)
        {
            await disable.ClickAsync();
            await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已生效");
        }

        await page.GotoAsync($"/admin/plugins?uninstall={EventsPluginPackage.Id}");
        var dialog = page.Locator("#np-plugin-uninstall");
        await ExpectVisibleAsync(dialog);
        await dialog.Locator("input[name=deleteData]").CheckAsync();
        await dialog.Locator("input[name=confirm]").CheckAsync();
        await dialog.Locator("button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator($"tbody tr[data-plugin='{EventsPluginPackage.Id}']")).ToHaveCountAsync(0);
    }
}
