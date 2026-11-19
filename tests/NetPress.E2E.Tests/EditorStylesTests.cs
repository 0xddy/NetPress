using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>在同一临时站点验证样式剪贴板、完整区块往返及保存发布的真实浏览器流程。</summary>
public sealed class EditorStylesTests(HostFixture host) : E2EFlow(host)
{
    private const string Fixture = """
        {"v":1,"blocks":[
          {"id":"source01","type":"core/paragraph","attrs":{"text":"来源第一段，带有<strong>强调</strong>。","align":"center","className":"source-alpha"}},
          {"id":"source02","type":"core/paragraph","attrs":{"text":"来源第二段，使用另一种样式。","align":"right","className":"source-beta"}},
          {"id":"sourcegp","type":"core/group","name":"来源组内部名称","attrs":{"tagName":"section","align":"wide","backgroundColor":"surface","textColor":"primary","padding":"30","className":"source-group","style":"legacy-variant","future":{"value":7}},"children":[
            {"id":"sourcech","type":"core/paragraph","name":"来源子段","attrs":{"text":"组内来源<strong>正文</strong>。","align":"center","className":"source-child"}},
            {"id":"unknown1","type":"future/card","attrs":{"payload":{"value":9}},"children":[{"id":"unknown2","type":"future/leaf","attrs":{"value":"未知子树数据"}}]}
          ]},
          {"id":"target01","type":"core/paragraph","name":"目标段落内部名称","v":3,"visibility":{"viewport":{"mobile":false}},"bindings":{"className":{"source":"future/style","args":{"key":"bound"}}},"ignoredHookedBlocks":["future/after"],"attrs":{"text":"目标正文保留<strong>富文本</strong>。","align":"right","className":"bound-target","lock":{"move":true,"remove":true},"future":{"value":42}}},
          {"id":"target02","type":"core/heading","name":"目标标题内部名称","attrs":{"text":"目标标题正文。","level":3,"align":"center","className":"old-heading","style":"legacy-heading","anchor":"target-heading"}},
          {"id":"targetgp","type":"core/group","name":"目标组内部名称","bindings":{"textColor":{"source":"future/color","args":{"key":"bound"}}},"attrs":{"tagName":"aside","align":"full","backgroundColor":"border","textColor":"text","padding":"10","className":"old-group","style":"legacy-target","anchor":"target-group","lock":{"move":true,"remove":true},"templateLock":"all","marginTop":"legacy-margin"},"children":[
            {"id":"targetch","type":"core/paragraph","name":"目标子段内部名称","attrs":{"text":"组内目标正文保持。","align":"right","className":"old-child"}},
            {"id":"targetc2","type":"core/paragraph","attrs":{"text":"未支持来源的目标子段。","className":"unmatched-child"}}
          ]},
          {"id":"emptysrc","type":"core/paragraph","attrs":{"text":"没有样式的来源。"}}
        ]}
        """;

    private readonly List<string> _accessibilityFailures = [];

    /// <summary>一个 Fact 串起菜单、权限、广播与按位粘贴、撤销、跨页完整复制、重开及发布。</summary>
    [Fact]
    public async Task 样式菜单及快捷键保留正文元数据_跨页完整剪贴板新ID_保存重开发布样式()
    {
        Ready();
        await using var session = await SignInAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            BaseURL = Host.BaseUrl,
            ViewportSize = new() { Width = 1440, Height = 1000 },
            Locale = "zh-CN",
            StorageState = await session.Context.StorageStateAsync(),
            Permissions = ["clipboard-read", "clipboard-write"],
        });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        page.PageError += static (_, error) => Console.WriteLine("[block-styles 页面错误] " + error);
        Console.WriteLine("[block-styles Chrome] " + browser.Version);
        try
        {
            await RunScenarioAsync(page, context, browser);
        }
        catch
        {
            foreach (var openPage in context.Pages.Where(static item => !item.IsClosed))
            {
                await ScreenshotAsync(openPage, $"failure-{context.Pages.ToList().IndexOf(openPage)}");
            }

            throw;
        }
    }

    /// <summary>所有数据更改经代码编辑器、菜单或原生键盘，REST 仅观察保存结果。</summary>
    private async Task RunScenarioAsync(IPage page, IBrowserContext context, IBrowser browser)
    {
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, "样式剪贴板验收 " + Guid.NewGuid().ToString("N")[..8]);
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+Alt+KeyM");
        await page.Locator("#npe-code-editor-body").FillAsync(Fixture);
        await page.GetByRole(AriaRole.Button, new() { Name = "退出代码编辑器", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveCountAsync(3);
        await SaveDraftAsync(page);
        await Assertions.Expect(page).ToHaveURLAsync(EditUrl());
        var id = ContentIdOf(page.Url);
        var pristine = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        AssertJson(JsonNode.Parse(Fixture)!, pristine);
        await OpenListAsync(page);

        // 初始空剪贴板、普通文字和实际权限拒绝均经浏览器 API，错误操作不能污染正文。
        await WriteClipboardAsync(page, "");
        await Row(page, 3).Locator(".npe-lv__button").ClickAsync();
        var menu = await OpenListMenuAsync(page, 3);
        await StyleItem(menu, "粘贴样式").ClickAsync();
        await ExpectSnackbarAsync(page, "无法粘贴样式。在复制的内容中找不到区块样式。");
        await ExpectVisibleAsync(menu);
        await WriteClipboardAsync(page, "普通文字不是区块树");
        await StyleItem(menu, "粘贴样式").ClickAsync();
        await ExpectSnackbarAsync(page, "无法粘贴样式。在复制的内容中找不到区块样式。");
        await context.ClearPermissionsAsync();
        await context.GrantPermissionsAsync(["clipboard-write"], new() { Origin = Host.BaseUrl });
        Assert.Equal("denied", await page.EvaluateAsync<string>(
            "async () => (await navigator.permissions.query({name: 'clipboard-read'})).state"));
        await StyleItem(menu, "粘贴样式").ClickAsync();
        await ExpectSnackbarAsync(page, "无法粘贴样式。请先允许浏览器剪贴板权限，然后再继续。");
        await ScreenshotAsync(page, "01-permission-notice");
        await CloseMenuAsync(page);
        await ExpectSavedAsync(page);
        await context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = Host.BaseUrl });

        // 画布菜单的独立样式组没有图标及快捷键标签，复制后菜单与已保存状态保持。
        await page.Locator(".npe-doc > p").First.ClickAsync();
        menu = await OpenCanvasMenuAsync(page);
        await Assertions.Expect(menu.Locator(".npe-c-menu__group").First.Locator(".npe-c-menu__text > span:first-child"))
            .ToHaveTextAsync(["复制", "剪切", "创建副本", "在之前添加", "在之后添加"]);
        // 菜单可增加批注等独立分组，按复制样式入口查找其语义父组。
        var styleGroup = StyleItem(menu, "复制样式").Locator("..");
        await Assertions.Expect(styleGroup).ToHaveAttributeAsync("role", "group");
        await Assertions.Expect(styleGroup.GetByRole(AriaRole.Menuitem)).ToHaveTextAsync(["复制样式", "粘贴样式"]);
        await Assertions.Expect(styleGroup.Locator("svg, .npe-c-menu__icon, .npe-c-menu__shortcut")).ToHaveCountAsync(0);
        await StyleItem(menu, "复制样式").ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        await ExpectVisibleAsync(menu);
        AssertJson(ClipboardTree(Blocks(pristine)[0]!), await ReadClipboardAsync(page));
        await ScreenshotAsync(page, "02-canvas-menu-copied");
        await ScanAccessibilityAsync(page, "02-canvas-menu");
        await CloseMenuAsync(page);
        await ExpectSavedAsync(page);
        AssertJson(pristine, JsonNode.Parse(await FetchBodyAsync(page, id))!);

        // 单选列表粘贴只修改未绑定的对齐，锁、隐藏、身份、富文本及未知元数据逐项随整树比较。
        menu = await OpenListMenuAsync(page, 3);
        await StyleItem(menu, "粘贴样式").ClickAsync();
        await ExpectSnackbarAsync(page, "粘贴样式到 段落。");
        await ExpectVisibleAsync(menu);
        await Assertions.Expect(page.Locator(".npe-doc p").Filter(new() { HasText = "目标正文保留" })).ToHaveCSSAsync("text-align", "center");
        await ScreenshotAsync(page, "03-list-paste-result");
        await ScanAccessibilityAsync(page, "03-list-paste");
        await CloseMenuAsync(page);
        var expected = pristine.DeepClone();
        Attrs(expected, 3)["align"] = "center";
        await SaveAndAssertAsync(page, id, expected);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, pristine);

        // 一来源广播到段落和标题，列表 CtrlAltV 一次事务，一次撤销恢复两个目标。
        await SelectRangeAsync(page, 3, 4);
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 2 区块。");
        expected = pristine.DeepClone();
        Attrs(expected, 3)["align"] = "center";
        Attrs(expected, 4)["className"] = "source-alpha";
        Attrs(expected, 4).Remove("style");
        await SaveAndAssertAsync(page, id, expected);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, pristine);

        // 两来源按位配对，第一目标的绑定 className 保留，第二目标得到第二来源。
        await SelectRangeAsync(page, 0, 1);
        menu = await OpenListMenuAsync(page, 1);
        await StyleItem(menu, "复制样式").ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        AssertJson(ClipboardTree(Blocks(pristine)[0]!, Blocks(pristine)[1]!), await ReadClipboardAsync(page));
        await CloseMenuAsync(page);
        await ExpectSavedAsync(page);
        await SelectRangeAsync(page, 3, 4);
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 2 区块。");
        expected = pristine.DeepClone();
        Attrs(expected, 3)["align"] = "center";
        Attrs(expected, 4)["align"] = "right";
        Attrs(expected, 4)["className"] = "source-beta";
        Attrs(expected, 4).Remove("style");
        await SaveAndAssertAsync(page, id, expected);

        // 空样式来源清除已有样式，画布快捷键不能改动标题级别、锚点及正文。
        await CopyStylesFromRowAsync(page, 6);
        await SelectHeadingAsync(page);
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 标题。");
        var cleared = expected.DeepClone();
        Attrs(cleared, 4).Remove("align");
        Attrs(cleared, 4).Remove("className");
        await SaveAndAssertAsync(page, id, cleared);
        await UndoAsync(page);
        await SaveAndAssertAsync(page, id, expected);

        // 组的颜色、间距、宽度和子段按能力配对，绑定颜色与目标容器结构保持。
        await CopyStylesFromRowAsync(page, 2);
        var groupClipboard = await ReadClipboardAsync(page);
        AssertJson(ClipboardTree(Blocks(pristine)[2]!), groupClipboard);
        menu = await OpenListMenuAsync(page, 5);
        await StyleItem(menu, "粘贴样式").ClickAsync();
        await ExpectSnackbarAsync(page, "粘贴样式到 组。");
        await ExpectVisibleAsync(menu);
        await CloseMenuAsync(page);
        Attrs(expected, 5)["align"] = "wide";
        Attrs(expected, 5)["backgroundColor"] = "surface";
        Attrs(expected, 5)["padding"] = "30";
        // 组已支持垂直外边距，来源未设置时粘贴样式会清除目标旧值。
        Attrs(expected, 5).Remove("marginTop");
        Attrs(expected, 5)["className"] = "source-group";
        var childAttrs = Blocks(expected)[5]!["children"]![0]!["attrs"]!.AsObject();
        childAttrs["align"] = "center";
        childAttrs["className"] = "source-child";
        await SaveAndAssertAsync(page, id, expected);
        await ScreenshotAsync(page, "04-group-and-children");

        // 组到标题只传双方支持的属性，宽幅对齐与文字对齐语义分别保存。
        await SelectHeadingAsync(page);
        await page.Keyboard.PressAsync("ControlOrMeta+Alt+KeyV");
        await ExpectSnackbarAsync(page, "粘贴样式到 标题。");
        Attrs(expected, 4)["className"] = "source-group";
        Attrs(expected, 4)["backgroundColor"] = "surface";
        Attrs(expected, 4)["textColor"] = "primary";
        Attrs(expected, 4)["padding"] = "30";
        await SaveAndAssertAsync(page, id, expected);

        // 新页面没有来源状态，仍能读取原生剪贴板粘贴样式。
        var other = await context.NewPageAsync();
        other.SetDefaultTimeout(Timeout);
        await OpenBlockEditorAsync(other);
        await FillTitleAsync(other, "跨页面区块剪贴板 " + Guid.NewGuid().ToString("N")[..8]);
        await other.Locator(".npe-doc > p").FillAsync("跨页目标正文。");
        await other.Keyboard.PressAsync("ControlOrMeta+Alt+KeyV");
        await ExpectSnackbarAsync(other, "粘贴样式到 段落。");
        await Assertions.Expect(other.Locator(".npe-doc > p")).ToHaveClassAsync(new Regex("\\bsource-group\\b"));
        await SaveDraftAsync(other);
        var otherId = ContentIdOf(other.Url);
        var crossPageBody = JsonNode.Parse(await FetchBodyAsync(other, otherId))!;
        Assert.Equal("跨页目标正文。", Attrs(crossPageBody, 0)["text"]!.GetValue<string>());
        Assert.Equal("source-group", Attrs(crossPageBody, 0)["className"]!.GetValue<string>());
        Assert.Equal("surface", Attrs(crossPageBody, 0)["backgroundColor"]!.GetValue<string>());
        Assert.Equal("primary", Attrs(crossPageBody, 0)["textColor"]!.GetValue<string>());
        Assert.Equal("30", Attrs(crossPageBody, 0)["padding"]!.GetValue<string>());

        // 普通完整复制与原生复制快捷键都输出同一 v1 树，粘贴保留已知及未知子树数据并重发所有 ID。
        await page.BringToFrontAsync();
        await WriteClipboardAsync(page, "等待整块复制");
        menu = await OpenListMenuAsync(page, 2);
        await menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex(@"^复制(?:\s|$)") }).ClickAsync();
        await WaitForClipboardAsync(page, groupClipboard);
        await other.BringToFrontAsync();
        await other.Locator(".npe-doc > p").ClickAsync();
        await other.Keyboard.PressAsync("Escape");
        await Assertions.Expect(other.Locator(".npe-doc > p")).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));
        await other.Keyboard.PressAsync("ControlOrMeta+KeyV");
        await Assertions.Expect(other.Locator(".npe-doc > .npe-group")).ToHaveCountAsync(1);
        var copied = await SaveBodyAsync(other, otherId);
        AssertFreshCopy(Blocks(groupClipboard)[0]!, Assert.Single(Blocks(copied)), []);
        await OpenListAsync(other);
        await Row(other, 0).Locator(".npe-lv__button").ClickAsync();
        await other.Keyboard.PressAsync("Enter");
        await other.Keyboard.PressAsync("ControlOrMeta+KeyC");
        await WaitForClipboardAsync(other, ClipboardTree(Blocks(copied)[0]!));
        await other.Keyboard.PressAsync("ControlOrMeta+KeyV");
        var recopied = await SaveBodyAsync(other, otherId);
        AssertFreshCopy(Blocks(groupClipboard)[0]!, Assert.Single(Blocks(recopied)), BlockIds(Blocks(copied)[0]!));
        await ScreenshotAsync(other, "05-full-block-roundtrip");
        await other.ReloadAsync();
        await ExpectVisibleAsync(other.Locator(".npe-doc[contenteditable=true]"));
        AssertJson(recopied, await SaveBodyAsync(other, otherId));
        await other.CloseAsync();

        await page.BringToFrontAsync();
        await page.ReloadAsync();
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        AssertJson(expected, await SaveBodyAsync(page, id));
        await ScreenshotAsync(page, "06-reopened-styles");
        await ScanAccessibilityAsync(page, "06-reopened-styles");
        await PublishAsync(page);
        await using var guest = await browser.NewContextAsync(new() { BaseURL = Host.BaseUrl, ViewportSize = new() { Width = 1440, Height = 1000 } });
        var front = await guest.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        var response = await front.GotoAsync(await PermalinkAsync(page, id));
        Assert.NotNull(response);
        Assert.True(response.Ok);
        var publishedGroup = front.Locator("#target-group");
        await Assertions.Expect(publishedGroup).ToHaveClassAsync(new Regex("\\balignwide\\b"));
        await Assertions.Expect(publishedGroup).ToHaveClassAsync(new Regex("\\bhas-padding-30\\b"));
        await Assertions.Expect(publishedGroup).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");
        await Assertions.Expect(publishedGroup).ToHaveCSSAsync("color", "rgb(31, 35, 40)");
        await Assertions.Expect(publishedGroup).ToHaveCSSAsync("padding-top", "20px");
        await Assertions.Expect(publishedGroup.Locator("p").First).ToHaveTextAsync("组内目标正文保持。");
        await Assertions.Expect(publishedGroup.Locator("p").First).ToHaveCSSAsync("text-align", "center");
        await Assertions.Expect(front.Locator("#target-heading")).ToHaveClassAsync(new Regex("\\bsource-group\\b"));
        await Assertions.Expect(front.Locator("#target-heading")).ToHaveCSSAsync("text-align", "right");
        await ScreenshotAsync(front, "07-published-css");
        await ScanAccessibilityAsync(front, "07-published-css");
        Assert.Empty(_accessibilityFailures);
    }

    /// <summary>按文档顶层次序定位列表行，子树展开不影响索引。</summary>
    private static ILocator Row(IPage page, int index) => page.Locator(".npe-lv tr[role=row][aria-level='1']").Nth(index);

    /// <summary>样式菜单标签必须精确匹配，不容许附加快捷键文案。</summary>
    private static ILocator StyleItem(ILocator menu, string name) => menu.GetByRole(AriaRole.Menuitem, new() { Name = name, Exact = true });

    /// <summary>打开文档列表，兼容重新打开编辑器时的外壳偏好。</summary>
    private static async Task OpenListAsync(IPage page)
    {
        var toggle = page.Locator(".npe-header__overview-toggle");
        if (await toggle.GetAttributeAsync("aria-expanded") != "true")
            await toggle.ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-lv"));
    }

    /// <summary>列表行菜单保持已有多选，不能先单击行取消范围。</summary>
    private static async Task<ILocator> OpenListMenuAsync(IPage page, int index)
    {
        await Row(page, index).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        var menu = page.GetByRole(AriaRole.Menu);
        await ExpectVisibleAsync(menu);
        return menu;
    }

    /// <summary>从画布浮动工具栏进入区块菜单。</summary>
    private static async Task<ILocator> OpenCanvasMenuAsync(IPage page)
    {
        await page.Locator(".npe-wbt[role=toolbar]").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        var menu = page.GetByRole(AriaRole.Menu);
        await ExpectVisibleAsync(menu);
        return menu;
    }

    /// <summary>关闭操作后仍保持打开的菜单。</summary>
    private static async Task CloseMenuAsync(IPage page)
    {
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.GetByRole(AriaRole.Menu)).ToHaveCountAsync(0);
    }

    /// <summary>通过两次真实列表点击建立连续多选。</summary>
    private static async Task SelectRangeAsync(IPage page, int first, int last)
    {
        await Row(page, first).Locator(".npe-lv__button").ClickAsync();
        await Row(page, last).Locator(".npe-lv__button").ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
    }

    /// <summary>从列表选择标题，按回车将该区块的选区和焦点送回画布。</summary>
    private static async Task SelectHeadingAsync(IPage page)
    {
        await OpenListAsync(page);
        var row = Row(page, 4).Locator(".npe-lv__button");
        await row.ClickAsync();
        await row.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".npe-wbt__switcher button"))
            .ToHaveAttributeAsync("aria-label", "三级标题：更改区块类型或样式");
        await Assertions.Expect(page.Locator(".npe-doc")).ToBeFocusedAsync();
    }

    /// <summary>列表单选复制样式，等待真实剪贴板写入的通知。</summary>
    private static async Task CopyStylesFromRowAsync(IPage page, int index)
    {
        await Row(page, index).Locator(".npe-lv__button").ClickAsync();
        var menu = await OpenListMenuAsync(page, index);
        await StyleItem(menu, "复制样式").ClickAsync();
        await ExpectSnackbarAsync(page, "样式已复制到剪贴板。");
        await CloseMenuAsync(page);
    }

    /// <summary>读取已授权的真实系统剪贴板。</summary>
    private static async Task<JsonNode> ReadClipboardAsync(IPage page) =>
        JsonNode.Parse(await page.EvaluateAsync<string>("() => navigator.clipboard.readText()"))!;

    /// <summary>设置外部剪贴板输入，用于错误场景及确认下一次真实复制确实写入。</summary>
    private static async Task WriteClipboardAsync(IPage page, string text) =>
        await page.EvaluateAsync("text => navigator.clipboard.writeText(text)", text);

    /// <summary>等待异步原生复制完成，再比较完整的 text/plain 树。</summary>
    private static async Task WaitForClipboardAsync(IPage page, JsonNode expected)
    {
        await page.WaitForFunctionAsync("async id => { try { return JSON.parse(await navigator.clipboard.readText()).blocks[0].id === id; } catch { return false; } }",
            expected["blocks"]![0]!["id"]!.GetValue<string>());
        AssertJson(expected, await ReadClipboardAsync(page));
    }

    /// <summary>完整剪贴板仅包含版本和选中的根区块。</summary>
    private static JsonObject ClipboardTree(params JsonNode[] blocks) => new()
    {
        ["v"] = 1,
        ["blocks"] = new JsonArray(blocks.Select(static block => block.DeepClone()).ToArray()),
    };

    /// <summary>取得根区块数组。</summary>
    private static JsonArray Blocks(JsonNode tree) => tree["blocks"]!.AsArray();

    /// <summary>取得指定根区块的属性对象。</summary>
    private static JsonObject Attrs(JsonNode tree, int index) => Blocks(tree)[index]!["attrs"]!.AsObject();

    /// <summary>比较完整树，自动覆盖正文、元数据及未参与样式传递的属性。</summary>
    private static void AssertJson(JsonNode expected, JsonNode actual)
    {
        var left = expected.DeepClone();
        var right = actual.DeepClone();
        OmitEmptyChildren(left);
        OmitEmptyChildren(right);
        Assert.True(JsonNode.DeepEquals(left, right), $"预期 {left.ToJsonString()}{Environment.NewLine}实际 {right.ToJsonString()}");
    }

    /// <summary>服务端输出空 children，编辑器省略空 children，比较时只规范化这一等价表示。</summary>
    private static void OmitEmptyChildren(JsonNode node)
    {
        if (node["blocks"] is JsonArray blocks)
        {
            foreach (var block in blocks)
                OmitEmptyChildren(block!);
            return;
        }

        if (node["children"] is not JsonArray children)
            return;
        foreach (var child in children)
            OmitEmptyChildren(child!);
        if (children.Count == 0)
            node.AsObject().Remove("children");
    }

    /// <summary>递归读取所有区块身份，包含未知区块的原始子树。</summary>
    private static string[] BlockIds(JsonNode block) =>
        [block["id"]!.GetValue<string>(), .. (block["children"]?.AsArray() ?? []).SelectMany(static child => BlockIds(child!))];

    /// <summary>去除身份后的树必须完全相同，所有新身份互异且与原树和上次副本都不相交。</summary>
    private static void AssertFreshCopy(JsonNode source, JsonNode? copy, string[] previousIds)
    {
        Assert.NotNull(copy);
        var ids = BlockIds(copy);
        Assert.All(ids, static id => Assert.Matches("^[0-9a-hjkmnp-tv-z]{8}$", id));
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(ids.Intersect(BlockIds(source).Concat(previousIds), StringComparer.Ordinal));
        var normalized = copy.DeepClone();
        RestoreIds(source, normalized);
        AssertJson(source, normalized);
    }

    /// <summary>只在断言用副本上还原身份，便于完整比较其余 JSON 数据。</summary>
    private static void RestoreIds(JsonNode source, JsonNode copy)
    {
        copy["id"] = source["id"]!.DeepClone();
        if (source["children"] is not JsonArray { Count: > 0 } children)
            return;
        Assert.Equal(children.Count, copy["children"]!.AsArray().Count);
        for (var index = 0; index < children.Count; index++)
            RestoreIds(children[index]!, copy["children"]![index]!);
    }

    /// <summary>通过真实顶栏按钮执行一步撤销。</summary>
    private static Task UndoAsync(IPage page) => page.Locator(".npe-app__header")
        .GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    /// <summary>复制与失败粘贴不能进入脏状态。</summary>
    private static async Task ExpectSavedAsync(IPage page)
    {
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
        await Assertions.Expect(page.Locator(".npe-header__save-draft")).ToHaveCountAsync(0);
    }

    /// <summary>等待本次 CtrlS 的保存响应，避免上一条通知造成旧正文误判。</summary>
    private static async Task<JsonNode> SaveBodyAsync(IPage page, long id)
    {
        var response = await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("ControlOrMeta+KeyS"),
            response => response.Request.Method == "PUT" && new Uri(response.Url).AbsolutePath == $"/api/v1/content/post/{id}");
        Assert.True(response.Ok, await response.TextAsync());
        await ExpectSavedAsync(page);
        return JsonNode.Parse(await FetchBodyAsync(page, id))!;
    }

    /// <summary>保存后用整树比较覆盖所有非样式数据与区块次序。</summary>
    private static async Task SaveAndAssertAsync(IPage page, long id, JsonNode expected) =>
        AssertJson(expected, await SaveBodyAsync(page, id));

    /// <summary>字体与浮层稳定后保存真实截图，不依赖外部 WordPress 测量文件。</summary>
    private static async Task ScreenshotAsync(IPage page, string name)
    {
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        var overlay = page.Locator("[role=menu]:visible").Last;
        if (await overlay.CountAsync() > 0)
        {
            var element = await overlay.ElementHandleAsync();
            Assert.NotNull(element);
            await element.WaitForElementStateAsync(ElementState.Stable);
        }

        var directory = Path.Combine(RepoPaths.Artifacts, "block-styles");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new() { Path = Path.Combine(directory, name + ".png"), Animations = ScreenshotAnimations.Disabled });
    }

    /// <summary>记录关键状态的 axe 报告，场景末尾统一要求严重问题为零。</summary>
    private async Task ScanAccessibilityAsync(IPage page, string stage)
    {
        var result = await page.RunAxe();
        var severe = result.Violations.Where(static violation => violation.Impact is "critical" or "serious").ToArray();
        var report = $"{stage} axe critical/serious {severe.Length}" + Environment.NewLine
            + string.Join(Environment.NewLine, result.Violations.Select(violation =>
                $"[{violation.Impact}] {violation.Id} {violation.Help} "
                + string.Join(Environment.NewLine, violation.Nodes.Select(static node => node.Html))));
        Console.WriteLine(report);
        _accessibilityFailures.AddRange(severe.Select(violation => $"{stage} {violation.Id}"));
        var directory = Path.Combine(RepoPaths.Artifacts, "block-styles");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, stage + "-axe.txt"), report, TestContext.Current.CancellationToken);
    }
}
