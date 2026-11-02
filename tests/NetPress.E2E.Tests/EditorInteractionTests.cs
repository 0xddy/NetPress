using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 画布交互（38 第 5 周，按 E1–E4）：登录一次，连着走斜杠菜单、区块工具栏（变换 / 移动）、插入器；再一条走列表视图、
/// 行内格式与链接、多选——键盘全流程。每一段都新开一篇文章，换页时上一段没保存的字由离开确认放行。
/// 43 起外壳照 WordPress 重做：区块工具栏与行内格式并成一条 <c>.npe-wbt</c>，插入器与列表视图在左次栏。
/// </summary>
public sealed class EditorInteractionTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 单块HTML编辑拒绝非法标记_段落标题与代码保存重开保留身份与邻块()
    {
        Ready();
        await using var session = await SignInAsync();
        AcceptDialogs(session.Page);
        var page = await OpenEditorAsync(session);
        await FillTitleAsync(page, "单块 HTML 往返");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("前邻块");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("原段落");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("## 原标题");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("后邻块");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("/代码");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.InsertTextAsync("初始代码");
        await OpenBlockPanelsAsync(page);
        await page.GetByRole(AriaRole.Textbox, new() { Name = "语言", Exact = true }).FillAsync("html");
        await Assertions.Expect(page.Locator(".npe-doc > pre")).ToHaveAttributeAsync("data-language", "html");
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var baseline = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        var expected = baseline.DeepClone();
        Assert.Equal("core/code", baseline["blocks"]![4]!["type"]!.GetValue<string>());
        Assert.Equal("html", BlockAttrs(baseline, 4)["language"]!.GetValue<string>());

        // 经真实单选菜单打开源码，危险输入只留在对话框里，画布及已存草稿均不得变化。
        await TopLevelBlockRow(page, 1).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "编辑为 HTML", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "编辑为 HTML", Exact = true });
        var source = dialog.Locator("textarea");
        await Assertions.Expect(source).ToHaveValueAsync("<p>原段落</p>");
        const string invalid = "<p>原段落<script>window.blockHtmlScriptExecuted = true</script></p>";
        await source.FillAsync(invalid);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await ExpectVisibleAsync(dialog.GetByRole(AriaRole.Alert));
        await Assertions.Expect(source).ToHaveValueAsync(invalid);
        await Assertions.Expect(page.Locator(".npe-doc > *")).ToHaveTextAsync(["前邻块", "原段落", "原标题", "后邻块", "初始代码"]);
        Assert.True(JsonNode.DeepEquals(baseline, JsonNode.Parse(await FetchBodyAsync(page, id))));
        Assert.False(await page.EvaluateAsync<bool>("() => window.blockHtmlScriptExecuted === true"));
        await CaptureEditorAsync(page, "block-html", "invalid-script");

        // 修正同一份源码，行内富文本走普通草稿保存通道；标题还可调整级别。
        const string paragraph = "修改<strong>粗体</strong>与<em>强调</em><a href=\"https://example.com/html\">链接</a><br><code>代码</code>";
        await source.FillAsync($"<p>{paragraph}</p>");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitem)).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > p strong")).ToHaveTextAsync("粗体");
        await Assertions.Expect(page.Locator(".npe-doc > p em")).ToHaveTextAsync("强调");
        await Assertions.Expect(page.Locator(".npe-doc > p a")).ToHaveAttributeAsync("href", "https://example.com/html");
        await Assertions.Expect(page.Locator(".npe-doc > p br")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-doc > p code")).ToHaveTextAsync("代码");
        // 标题改走画布工具栏入口，两处菜单在应用后都应关闭。
        await page.Locator(".npe-doc > h2").ClickAsync();
        await page.Locator(".npe-doc > h2").HoverAsync();
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "编辑为 HTML", Exact = true }).ClickAsync();
        await Assertions.Expect(source).ToHaveValueAsync("<h2>原标题</h2>");
        await source.FillAsync("<h3>修改<em>标题</em></h3>");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitem)).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > h3 em")).ToHaveTextAsync("标题");
        BlockAttrs(expected, 1)["text"] = paragraph;
        BlockAttrs(expected, 2)["text"] = "修改<em>标题</em>";
        BlockAttrs(expected, 2)["level"] = 3;

        // 代码只允许转义后的字面文本；拒绝嵌套标记后仍可修正同一份草稿。
        await TopLevelBlockRow(page, 4).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "编辑为 HTML", Exact = true }).ClickAsync();
        await Assertions.Expect(source).ToHaveValueAsync("<pre><code>初始代码</code></pre>");
        const string invalidCode = "<pre><code><strong>不允许的嵌套标记</strong></code></pre>";
        await source.FillAsync(invalidCode);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await ExpectVisibleAsync(dialog.GetByRole(AriaRole.Alert));
        await Assertions.Expect(source).ToHaveValueAsync(invalidCode);
        Assert.Equal("初始代码", await page.Locator(".npe-doc > pre > code").TextContentAsync());
        await CaptureEditorAsync(page, "block-html", "invalid-code-markup");
        const string codeText = "\n  <strong>字面量</strong> &amp; &#65; & < >\n\n\tconsole.log(\"中文\");\n  ";
        const string codeSource = "<pre><code>\n  &lt;strong&gt;字面量&lt;/strong&gt; &amp;amp; &amp;#65; &amp; &lt; &gt;\n\n\tconsole.log(\"中文\");\n  </code></pre>";
        await source.FillAsync(codeSource);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        Assert.Equal(codeText, await page.Locator(".npe-doc > pre > code").TextContentAsync());
        await Assertions.Expect(page.Locator(".npe-doc > pre > code > *")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > pre")).ToHaveAttributeAsync("data-language", "html");
        BlockAttrs(expected, 4)["text"] = codeText;
        await SaveDraftAsync(page);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));

        // 全树比较同时检查原 ID、顺序及邻块；重开后仍由视觉画布呈现富文本。
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npe-doc > *")).ToHaveCountAsync(5);
        await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveTextAsync("前邻块");
        await Assertions.Expect(page.Locator(".npe-doc > p").Last).ToHaveTextAsync("后邻块");
        await Assertions.Expect(page.Locator(".npe-doc > p strong")).ToHaveTextAsync("粗体");
        await Assertions.Expect(page.Locator(".npe-doc > p em")).ToHaveTextAsync("强调");
        await Assertions.Expect(page.Locator(".npe-doc > p a")).ToHaveAttributeAsync("href", "https://example.com/html");
        await Assertions.Expect(page.Locator(".npe-doc > p br")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-doc > p code")).ToHaveTextAsync("代码");
        await Assertions.Expect(page.Locator(".npe-doc > h3 em")).ToHaveTextAsync("标题");
        Assert.Equal(codeText, await page.Locator(".npe-doc > pre > code").TextContentAsync());
        await Assertions.Expect(page.Locator(".npe-doc > pre")).ToHaveAttributeAsync("data-language", "html");
        await Assertions.Expect(page.Locator(".npe-doc > pre > code > *")).ToHaveCountAsync(0);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));
        await CaptureEditorAsync(page, "block-html", "saved-reopened");

        // 再开单块源码确认只转义一层，前台预览仍显示原始空行、缩进和实体字面值。
        await OpenBlockPanelsAsync(page);
        await TopLevelBlockRow(page, 4).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "编辑为 HTML", Exact = true }).ClickAsync();
        await Assertions.Expect(source).ToHaveValueAsync(codeSource);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        var preview = await session.Context.NewPageAsync();
        await preview.GotoAsync($"/_np/preview/{id}");
        await ExpectVisibleAsync(preview.Locator("pre > code"));
        await Assertions.Expect(preview.Locator("pre > code")).ToHaveAttributeAsync("class", "language-html");
        Assert.Equal(codeText, await preview.Locator("pre > code").TextContentAsync());
        await Assertions.Expect(preview.Locator("pre > code > *")).ToHaveCountAsync(0);
        await CaptureEditorAsync(preview, "block-html", "code-preview");
        await preview.CloseAsync();
    }

    private static async Task<IPage> OpenEditorAsync(AdminSession session)
    {
        var page = session.Page;
        // 点击 / 输入默认不限时：元素不可点就会永远等；统一给个上限，让卡住变成带原因的失败
        page.SetDefaultTimeout(Timeout);
        await OpenBlockEditorAsync(page);
        await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
        return page;
    }

    /// <summary>换页时放行离开确认（上一篇还有没保存的字）。</summary>
    private static void AcceptDialogs(IPage page) => page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

    [Fact]
    public async Task 斜杠菜单筛选回车插入_区块工具栏变换与移动_插入器搜索并插入()
    {
        Ready();
        await using var session = await SignInAsync();
        AcceptDialogs(session.Page);

        // —— 步骤：斜杠菜单筛选、回车插入区块 ——
        var page = await OpenEditorAsync(session);

        await page.Keyboard.TypeAsync("/");
        var menu = page.Locator(".npe-slash[role=listbox]");
        await ExpectVisibleAsync(menu);
        await Assertions.Expect(menu.Locator("[role=option]")).ToHaveCountAsync(9);
        await page.Keyboard.TypeAsync("引");
        await Assertions.Expect(menu.Locator("[role=option]")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(menu).ToHaveCountAsync(0);
        await page.Keyboard.TypeAsync("引文");
        await Assertions.Expect(page.Locator(".npe-doc > blockquote")).ToHaveTextAsync("引文");

        // Esc 关掉菜单并留下输入的字
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("/x");
        await ExpectVisibleAsync(menu);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(menu).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > p").Last).ToHaveTextAsync("/x");

        // —— 步骤：区块工具栏变换与移动 ——
        page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("第一段");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("第二段");
        await page.Keyboard.PressAsync("ArrowUp");

        var toolbar = page.Locator(".npe-wbt[role=toolbar]");
        await ExpectVisibleAsync(toolbar);
        var switcher = toolbar.Locator(".npe-wbt__switcher button");
        await Assertions.Expect(switcher).ToHaveAttributeAsync("aria-label", "段落：更改区块类型或样式");
        await switcher.ClickAsync();
        var items = page.Locator("[role=menu] [role=menuitemradio]");
        await Assertions.Expect(items).ToHaveTextAsync(["段落", "标题", "列表", "引用", "代码"]);
        await items.Filter(new LocatorFilterOptions { HasText = "标题" }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("第一段");
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已变成标题");

        await Assertions.Expect(switcher).ToHaveAttributeAsync("aria-label", "标题：更改区块类型或样式");
        await toolbar.Locator(".npe-wbt__mover-btn[aria-label=下移]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > *").First).ToHaveTextAsync("第二段");
        await Assertions.Expect(toolbar.Locator(".npe-wbt__mover-btn[aria-label=下移]")).ToBeDisabledAsync();

        // 键盘：Ctrl Alt ↑ 上移回去，Ctrl Shift D 重复一份
        await page.Keyboard.PressAsync("Control+Alt+ArrowUp");
        await Assertions.Expect(page.Locator(".npe-doc > *").First).ToHaveTextAsync("第一段");
        await page.Keyboard.PressAsync("Control+Shift+d");
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveCountAsync(2);

        // 在块内只放光标，从工具栏把手拖到末段下方，移动完整标题且不生成副本。
        await page.Locator(".npe-doc").FocusAsync();
        await page.Keyboard.PressAsync("Control+Home");
        var lastBlock = page.Locator(".npe-doc > *").Last;
        var lastBox = (await lastBlock.BoundingBoxAsync())!;
        await toolbar.Locator(".npe-wbt__drag").DragToAsync(lastBlock, new()
        {
            TargetPosition = new TargetPosition { X = lastBox.Width / 2, Y = lastBox.Height - 1 },
        });
        await Assertions.Expect(page.Locator(".npe-doc > *")).ToHaveTextAsync(["第一段", "第二段", "第一段"]);

        // —— 步骤：插入器搜索并插入 ——
        page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("一段");

        await page.ClickAsync(".npe-header__inserter-toggle");
        var panel = page.Locator(".npe-ins");
        await ExpectVisibleAsync(panel);
        await Assertions.Expect(panel.Locator(".npe-ins-search__input")).ToBeFocusedAsync();
        foreach (var group in new[] { "文字", "媒体", "设计" })
        {
            await Assertions.Expect(panel.Locator(".npe-ins__panel-title", new LocatorLocatorOptions { HasText = group }))
                .ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        }

        // 快速逐字输入中文也要保持字序与光标位置（回归：曾把「分隔」输成「隔分」）。
        await page.Keyboard.TypeAsync("分隔");
        await Assertions.Expect(panel.Locator(".npe-ins-search__input")).ToHaveValueAsync("分隔");
        Assert.Equal(2, await panel.Locator(".npe-ins-search__input").EvaluateAsync<int>("element => element.selectionStart"));
        await Assertions.Expect(panel.Locator(".npe-ins-item")).ToHaveCountAsync(1);
        await panel.Locator(".npe-ins-item").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > hr")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已插入分隔符");

        // 插完面板不关（同 WordPress，可以接着插）：清掉搜索词，最近使用排最前
        await panel.Locator("button[aria-label=重置搜索]").ClickAsync();
        await Assertions.Expect(panel.Locator(".npe-ins-search__input")).ToHaveValueAsync("");
        await Assertions.Expect(panel.Locator(".npe-ins__panel-title").First).ToHaveTextAsync("最近使用");

        // 搜索无匹配时显示 WordPress 的空态提示。
        await panel.Locator(".npe-ins-search__input").FillAsync("轮播");
        await Assertions.Expect(panel.Locator(".npe-ins-empty.is-search")).ToHaveTextAsync("未找到结果。");
        await panel.Locator("button[aria-label='关闭区块插入器']").ClickAsync();
        await Assertions.Expect(panel).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task 列表视图点行选中键盘走_行内格式与链接_多选包进分组()
    {
        Ready();
        await using var session = await SignInAsync();
        AcceptDialogs(session.Page);

        // —— 步骤：文档概览的列表视图：点行选中、关掉把焦点还给画布 ——
        var page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("## 标题一");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("正文");

        await page.Keyboard.PressAsync("Shift+Alt+o");
        var list = page.Locator(".npe-lv");
        await ExpectVisibleAsync(list);
        await Assertions.Expect(list.Locator("table[role=treegrid]")).ToHaveAttributeAsync("aria-label", "区块导航结构");
        var rows = list.Locator("tr[role=row]");
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Assertions.Expect(rows.Locator(".npe-lv__title")).ToHaveTextAsync(["标题一", "段落"]);
        await Assertions.Expect(rows.First).ToHaveAttributeAsync("aria-level", "1");

        await rows.First.Locator(".npe-lv__button").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));

        // 关掉概览：焦点回画布，区块工具栏跟着出来，指着刚选中的那个标题
        await page.Locator(".npe-list-view-panel button[aria-label=关闭]").ClickAsync();
        await Assertions.Expect(list).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".npe-wbt__switcher button")).ToHaveAttributeAsync("aria-label", "标题：更改区块类型或样式");

        // —— 步骤：行内格式与链接（并进区块工具栏的「文字格式」一组） ——
        page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("加粗这段");
        await page.Keyboard.PressAsync("Shift+Home");
        // 正在打字时工具栏收起（同 WordPress）：鼠标动一下它就回来
        await page.Locator(".npe-doc > p").First.HoverAsync();

        var formats = page.Locator(".npe-wbt__group--formats");
        await ExpectVisibleAsync(formats);
        await formats.Locator("button[aria-label=粗体]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc strong")).ToHaveTextAsync("加粗这段");
        await Assertions.Expect(formats.Locator("button[aria-label=粗体]")).ToHaveAttributeAsync("aria-pressed", "true");

        await page.Keyboard.PressAsync("Control+k");
        var popover = page.Locator(".npe-wlink[role=dialog]");
        await ExpectVisibleAsync(popover);
        // 后台的命令面板不该被同一个 Ctrl K 打开；地址框拿到焦点再打字
        await Assertions.Expect(page.Locator(".np-cmdk-q")).ToHaveCountAsync(0);
        await Assertions.Expect(popover.Locator(".npe-wlink__input")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("example.com/a");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(popover).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc a")).ToHaveAttributeAsync("href", "https://example.com/a");
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已加链接");

        await SaveDraftAsync(page);
        Assert.Contains("https://example.com/a", await FetchBodyAsync(page, ContentIdOf(page.Url)), StringComparison.Ordinal);

        // —— 步骤：多选：Esc 选中整块，Shift ↑ 向上多选，包进分组 ——
        page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("一");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("二");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("三");

        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Shift+ArrowUp");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-multi")).ToHaveCountAsync(2);
        var multi = page.Locator(".npe-wbt[role=toolbar]");
        await Assertions.Expect(multi).ToHaveAttributeAsync("aria-label", "已选 2 个区块");
        await Assertions.Expect(multi.Locator(".npe-wbt__count")).ToHaveTextAsync("2 个区块");
        await multi.Locator("button[aria-label=组合]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group > p")).ToHaveCountAsync(2);

        // 从最后一个子段倒选到第一个，创建副本后保存重开；父组和组外段落都只保留一份。
        await page.Locator(".npe-doc > .npe-group > p").First.ClickAsync();
        var overview = page.Locator(".npe-header__overview-toggle");
        if (await overview.GetAttributeAsync("aria-expanded") != "true")
            await overview.ClickAsync();
        var children = list.Locator("tr[role=row][aria-level='2']");
        await Assertions.Expect(children).ToHaveCountAsync(2);
        await children.Last.Locator(".npe-lv__button").ClickAsync();
        await children.First.Locator(".npe-lv__button").ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await Assertions.Expect(list.Locator("tr[aria-selected=true][aria-level='2']")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group > .npe-multi")).ToHaveCountAsync(2);
        await children.First.GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "创建副本", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group > p")).ToHaveTextAsync(["二", "三", "二", "三"]);
        await SaveDraftAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveTextAsync("一");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group > p")).ToHaveTextAsync(["二", "三", "二", "三"]);
    }
}
