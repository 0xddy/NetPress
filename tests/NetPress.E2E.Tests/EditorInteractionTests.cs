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
    public async Task 单块HTML编辑拒绝非法标记_文字图片与表格保存重开保留身份与邻块()
    {
        Ready();
        await using var session = await SignInAsync();
        AcceptDialogs(session.Page);
        var page = await OpenEditorAsync(session);
        // 开发返修可只执行既有引用子场景，完整门禁仍从本条场景头部顺序运行。
        if (Environment.GetEnvironmentVariable("NETPRESS_E2E_EDITOR_SECTION") == "quote")
        {
            var uploaded = await UploadEditorImageAsync(page, "quote-focused-scene");
            var replacement = await UploadEditorImageAsync(page, "quote-replacement-seed");
            Assert.NotEqual(uploaded.GetProperty("id").GetInt64(), replacement.GetProperty("id").GetInt64());
            await CheckQuoteAsync(session, uploaded.GetProperty("id").GetInt64());
            return;
        }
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

        // 经真实单选菜单打开源码，危险输入只留在内联源码里，画布及已存草稿均不得变化。
        await OpenRowHtmlAsync(page, 1);
        var source = page.Locator("textarea.npe-block-html__source");
        await Assertions.Expect(source).ToHaveValueAsync("<p>原段落</p>");
        await Assertions.Expect(source).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("[aria-modal=true]:visible")).ToHaveCountAsync(0);
        const string invalid = "<p>原段落<script>window.blockHtmlScriptExecuted = true</script></p>";
        await ApplyHtmlAsync(page, invalid);
        await ExpectVisibleAsync(page.Locator(".npe-block-html__feedback [role=alert]"));
        await Assertions.Expect(source).ToHaveValueAsync(invalid);
        await Assertions.Expect(page.Locator(".npe-doc > :not(.npe-block-html)")).ToHaveTextAsync(["前邻块", "原段落", "原标题", "后邻块", "初始代码"]);
        Assert.True(JsonNode.DeepEquals(baseline, JsonNode.Parse(await FetchBodyAsync(page, id))));
        Assert.False(await page.EvaluateAsync<bool>("() => window.blockHtmlScriptExecuted === true"));
        await CaptureEditorAsync(page, "wp-block-controls", "desktop-invalid-script");
        await Assertions.Expect(page.Locator(".npe-block-html__feedback [role=alert]")).ToHaveTextAsync(
            "这段 HTML 包含当前区块无法保存的内容。请检查标签、属性和链接。");
        var saveRequests = 0;
        void CountSave(object? sender, IRequest request)
        {
            if (request.Method == "PUT" && new Uri(request.Url).AbsolutePath == $"/api/v1/content/post/{id}")
                Interlocked.Increment(ref saveRequests);
        }
        page.Request += CountSave;
        await page.Keyboard.PressAsync("ControlOrMeta+KeyS");
        await Assertions.Expect(source).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".npe-block-html__feedback [role=alert]")).ToBeVisibleAsync();
        // 两帧后检查请求与正文，避免把尚未分派的保存误判成已被阻止。
        await page.EvaluateAsync("() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))");
        Assert.Equal(0, Volatile.Read(ref saveRequests));
        page.Request -= CountSave;
        await page.GetByRole(AriaRole.Button, new() { Name = "恢复原内容", Exact = true }).ClickAsync();
        await Assertions.Expect(source).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > p").Nth(1)).ToHaveTextAsync("原段落");
        await OpenRowHtmlAsync(page, 1);

        // 修正同一份源码，行内富文本走普通草稿保存通道；标题还可调整级别。
        const string paragraph = "修改<strong>粗体</strong>与<em>强调</em><a href=\"https://example.com/html\">链接</a><br><code>代码</code>";
        await source.FillAsync($"<p>{paragraph}</p>");
        await page.Locator(".npe-doc > p").First.ClickAsync();
        await Assertions.Expect(source).ToHaveValueAsync($"<p>{paragraph}</p>");
        await SaveDraftAsync(page);
        Assert.Equal(paragraph, BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 1)["text"]!.GetValue<string>());
        await source.FocusAsync();
        await ReturnVisualAsync(page);
        await Assertions.Expect(source).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitem)).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > p strong")).ToHaveTextAsync("粗体");
        await Assertions.Expect(page.Locator(".npe-doc > p em")).ToHaveTextAsync("强调");
        await Assertions.Expect(page.Locator(".npe-doc > p a")).ToHaveAttributeAsync("href", "https://example.com/html");
        await Assertions.Expect(page.Locator(".npe-doc > p br")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-doc > p code")).ToHaveTextAsync("代码");
        await UndoEditorAsync(page);
        await Assertions.Expect(page.Locator(".npe-doc > p").Nth(1)).ToHaveTextAsync("原段落");
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "重做", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > p strong")).ToHaveTextAsync("粗体");
        // 标题改走画布工具栏入口，两处菜单在应用后都应关闭。
        await page.Locator(".npe-doc > h2").ClickAsync();
        await page.Locator(".npe-doc > h2").HoverAsync();
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "作为 HTML 编辑", Exact = true }).ClickAsync();
        await Assertions.Expect(source).ToHaveValueAsync("""<h2 class="wp-block-heading">原标题</h2>""");
        await ApplyHtmlAsync(page, "<h3>修改<em>标题</em></h3>");
        await Assertions.Expect(source).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByRole(AriaRole.Menuitem)).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-doc > h3 em")).ToHaveTextAsync("标题");
        BlockAttrs(expected, 1)["text"] = paragraph;
        BlockAttrs(expected, 2)["text"] = "修改<em>标题</em>";
        BlockAttrs(expected, 2)["level"] = 3;

        // 拒绝不能表达的元素后，仍可修正同一份草稿并保留字面尖括号。
        await OpenRowHtmlAsync(page, 4);
        await Assertions.Expect(source).ToHaveValueAsync("""<pre class="wp-block-code"><code class="language-html">初始代码</code></pre>""");
        const string invalidCode = "<pre><code><img src=x onerror=alert(1)>不允许的元素</code></pre>";
        await ApplyHtmlAsync(page, invalidCode);
        await ExpectVisibleAsync(page.Locator(".npe-block-html__feedback [role=alert]"));
        await Assertions.Expect(source).ToHaveValueAsync(invalidCode);
        Assert.Equal("初始代码", await page.Locator(".npe-doc > pre > code").TextContentAsync());
        await CaptureEditorAsync(page, "block-html", "invalid-code-markup");
        const string codeText = "\n  <strong>字面量</strong> &amp; &#65; & < >\n\n\tconsole.log(\"中文\");\n  ";
        const string codeSource = "<pre><code>\n  &lt;strong&gt;字面量&lt;/strong&gt; &amp;amp; &amp;#65; &amp; &lt; &gt;\n\n\tconsole.log(\"中文\");\n  </code></pre>";
        await ApplyHtmlAsync(page, codeSource);
        await Assertions.Expect(source).ToHaveCountAsync(0);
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
        await OpenRowHtmlAsync(page, 4);
        await Assertions.Expect(source).ToHaveValueAsync(codeSource.Replace("<pre><code>", """<pre class="wp-block-code"><code class="language-html">""", StringComparison.Ordinal));
        await ReturnVisualAsync(page);
        var preview = await session.Context.NewPageAsync();
        await preview.GotoAsync($"/_np/preview/{id}");
        await ExpectVisibleAsync(preview.Locator("pre > code"));
        await Assertions.Expect(preview.Locator("pre > code")).ToHaveAttributeAsync("class", "language-html");
        Assert.Equal(codeText, await preview.Locator("pre > code").TextContentAsync());
        await Assertions.Expect(preview.Locator("pre > code > *")).ToHaveCountAsync(0);
        await CaptureEditorAsync(preview, "block-html", "code-preview");
        // 在字面源码中仅选中“<strong>”，点击工具栏加粗，然后保存并在两个页面核对。
        var editorCode = page.Locator(".npe-doc > pre > code");
        await editorCode.ClickAsync();
        await editorCode.EvaluateAsync(
            """
            element => {
              const text = element.firstChild, start = text.textContent.indexOf('<strong>');
              const selection = element.ownerDocument.getSelection(), range = element.ownerDocument.createRange();
              range.setStart(text, start);
              range.setEnd(text, start + '<strong>'.length);
              selection.removeAllRanges();
              selection.addRange(range);
            }
            """);
        var bold = page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { NameRegex = new Regex("粗体|加粗") });
        await bold.ClickAsync();
        await Assertions.Expect(editorCode.Locator("strong")).ToHaveTextAsync("<strong>");
        await page.Keyboard.PressAsync("ControlOrMeta+z");
        await Assertions.Expect(editorCode.Locator("strong")).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+z");
        await Assertions.Expect(editorCode.Locator("strong")).ToHaveTextAsync("<strong>");
        await CaptureEditorAsync(page, "code-format", "selected-bold");
        await editorCode.Locator("strong").EvaluateAsync("element => element.ownerDocument.getSelection().selectAllChildren(element)");
        await page.Keyboard.PressAsync("ControlOrMeta+k");
        var linkEditor = page.Locator(".npe-wlink[role=dialog]");
        await Assertions.Expect(linkEditor.Locator(".npe-wlink__input")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("https://example.test/snippet");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(editorCode.Locator("a")).ToHaveTextAsync("<strong>");
        await SaveDraftAsync(page);
        var formattedAttrs = BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 4);
        Assert.Equal(codeText, formattedAttrs["text"]!.GetValue<string>());
        Assert.Contains("<strong>&lt;strong&gt;</strong>", formattedAttrs["formattedText"]!.GetValue<string>(), StringComparison.Ordinal);
        await page.ReloadAsync();
        await Assertions.Expect(editorCode.Locator("strong")).ToHaveTextAsync("<strong>");
        Assert.Equal(codeText, await editorCode.TextContentAsync());
        await preview.ReloadAsync();
        await Assertions.Expect(preview.Locator("pre > code a > strong")).ToHaveTextAsync("<strong>");
        await Assertions.Expect(preview.Locator("pre > code a")).ToHaveAttributeAsync("href", "https://example.test/snippet");
        Assert.Equal(codeText, await preview.Locator("pre > code").TextContentAsync());
        await preview.CloseAsync();

        // 独立文章分别收集失败，单个场景的菜单或焦点问题不能遮住后续验收。
        var failures = new List<Exception>();
        long? imageId = null;
        (string Name, Func<Task> Run)[] stages =
        [
            ("图片与表格", () => CheckFiguresAsync(session)),
            ("按钮视频与嵌入", () => CheckButtonVideoEmbedAsync(session)),
            ("分隔符与经典区块", async () => { imageId = await CheckSeparatorClassicAsync(session); }),
            ("文字全局样式", () => CheckTextGlobalStylesAsync(session)),
            ("引用", () => imageId is { } uploadedImageId
                ? CheckQuoteAsync(session, uploadedImageId)
                : Task.FromException(new InvalidOperationException("引用依赖的分隔符与经典区块场景未成功返回图片编号。"))),
            ("列表", () => CheckListAsync(session)),
        ];
        foreach (var stage in stages)
        {
            var existingPages = session.Context.Pages.ToArray();
            var viewport = page.ViewportSize;
            try
            {
                await stage.Run();
            }
            catch (Exception exception)
            {
                failures.Add(new InvalidOperationException(stage.Name, exception));
                Console.WriteLine($"HTML 独立子场景失败：{stage.Name}：{exception}");
            }
            finally
            {
                try
                {
                    // 关闭失败场景遗留的预览页，并还原下一个场景使用的编辑页状态。
                    foreach (var extraPage in session.Context.Pages.Except(existingPages).ToArray())
                        await extraPage.CloseAsync();
                    if (viewport is not null)
                        await page.SetViewportSizeAsync(viewport.Width, viewport.Height);
                    await page.ReloadAsync();
                }
                catch (Exception exception)
                {
                    failures.Add(new InvalidOperationException($"{stage.Name}后恢复编辑页", exception));
                }
            }
        }
        Assert.True(failures.Count == 0, new AggregateException("HTML 独立子场景集中检查失败", failures).ToString());
    }

    private static async Task SaveSiteChangesAsync(IPage page)
    {
        await page.Keyboard.PressAsync("ControlOrMeta+s");
        var changes = page.Locator(".npe-site-changes");
        await changes.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true }).ClickAsync();
        await Assertions.Expect(changes).ToHaveCountAsync(0);
    }

    private static async Task<ILocator> OpenAdvancedAsync(IPage page)
    {
        var panel = page.Locator("details").Filter(new() { Has = page.Locator("summary").GetByText("高级", new() { Exact = true }) });
        if (await panel.GetAttributeAsync("open") is null)
            await panel.Locator("summary").ClickAsync();
        return panel;
    }

    /// <summary>切到窄屏时编辑器自动收起桌面设置栏，通过顶栏重新打开区块设置。</summary>
    private static async Task ReopenCompactBlockSettingsAsync(IPage page)
    {
        var toggle = page.Locator(".npe-header__sidebar-toggle");
        await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-expanded", "false");
        await toggle.ClickAsync();
        await page.Locator(".npe-sidebar__tabs").GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
    }

    private static async Task CheckScopedCssAsync(IPage page, IPage front, long id, string rules)
    {
        await SelectTopLevelBlockAsync(page, 9);
        var advanced = await OpenAdvancedAsync(page);
        var input = advanced.GetByRole(AriaRole.Textbox, new() { Name = "额外 CSS" });
        await input.FillAsync("& + p {color:red}");
        await Assertions.Expect(input).ToHaveAttributeAsync("aria-invalid", "true");
        await input.FillAsync(rules);
        await Assertions.Expect(input).Not.ToHaveAttributeAsync("aria-invalid", "true");
        static async Task AssertScopedAsync(IPage surface)
        {
            await Assertions.Expect(surface.Locator("#scoped-p")).ToHaveCSSAsync("letter-spacing", "2.5px");
            await Assertions.Expect(surface.Locator("#scoped-p strong")).ToHaveCSSAsync("color", "rgb(18, 52, 86)");
            await Assertions.Expect(surface.Locator("#also-scoped")).ToHaveCSSAsync("word-spacing", "6px");
            await Assertions.Expect(surface.Locator("#plain-neighbor strong")).Not.ToHaveCSSAsync("color", "rgb(18, 52, 86)");
            await Assertions.Expect(surface.Locator("#plain-neighbor")).Not.ToHaveCSSAsync("word-spacing", "6px");
        }
        await AssertScopedAsync(page);
        var scope = await page.Locator("#scoped-p").EvaluateAsync<string>("p=>[...p.classList].find(c=>/^np-custom-css-[a-f0-9]{16}$/.test(c))");
        await UpdateAsync(page);
        var attributes = BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 9);
        Assert.Equal(rules, attributes["customCss"]!.GetValue<string>());
        Assert.DoesNotContain(scope, attributes["className"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        await page.ReloadAsync();
        await AssertScopedAsync(page);
        await front.SetViewportSizeAsync(900, 800);
        for (var visit = 0; visit < 2; visit++)
        {
            await front.ReloadAsync();
            await AssertScopedAsync(front);
            await Assertions.Expect(front.Locator("#scoped-p")).ToHaveClassAsync(new Regex(scope));
            var selector = "." + scope + " strong{";
            var styles = await front.Locator("style[nonce]").EvaluateAllAsync<string[]>("(tags, selector) => tags.map(tag => tag.textContent).filter(css => css.includes(selector))", selector);
            Assert.Equal(2, Assert.Single(styles).Split(selector, StringSplitOptions.None).Length);
        }
        await front.SetViewportSizeAsync(390, 844);
        await Assertions.Expect(front.Locator("#scoped-p")).Not.ToHaveCSSAsync("word-spacing", "6px");
        await Assertions.Expect(front.Locator("#scoped-p strong")).ToHaveCSSAsync("color", "rgb(18, 52, 86)");
    }

    private static async Task CheckListAsync(AdminSession session)
    {
        var page = session.Page;
        var id = await page.EvaluateAsync<long>(
            """
            async () => {
              const ctx=JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const response=await fetch(ctx.apiBase+'/content/post',{method:'POST',
                headers:{'Content-Type':'application/json',[ctx.csrf.header]:ctx.csrf.token},
                body:JSON.stringify({title:'列表编号与子项',status:'published',body:{v:1,blocks:[
                  {type:'core/list',attrs:{anchor:'ranked',customFontSize:'21px'},children:[
                    {type:'core/list-item',attrs:{text:'第一项'}},{type:'core/list-item',attrs:{text:'第二项'}}]},
                  {type:'core/list',attrs:{anchor:'plain-list'},children:[{type:'core/list-item',attrs:{text:'另一列表'}}]},
                  {type:'core/html',attrs:{html:'<ul id="raw-list"><li>手写列表</li></ul>'}}]}})});
              if(!response.ok)throw Error(await response.text());return (await response.json()).id;
            }
            """);
        await page.GotoAsync($"/admin/content/post/{id}?editor=block");
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 0);
        var inspector = page.Locator(".npe-list-inspector");
        var items = inspector.GetByRole(AriaRole.Tabpanel);
        await Assertions.Expect(inspector.GetByRole(AriaRole.Tab)).ToHaveCountAsync(3);
        await Assertions.Expect(items.Locator(".npe-lv__button")).ToHaveCountAsync(2);
        await items.GetByRole(AriaRole.Button, new() { Name = "添加 列表项" }).ClickAsync();
        await items.GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).First.ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^创建副本") }).ClickAsync();
        await Assertions.Expect(items.Locator(".npe-lv__button")).ToHaveCountAsync(4);
        await CaptureEditorAsync(page, "list-parent", "items");
        var toolbar = page.Locator(".npe-wbt");
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "顺序", Exact = true }).ClickAsync();
        await inspector.GetByRole(AriaRole.Tab, new() { Name = "设置", Exact = true }).ClickAsync();
        var start = inspector.GetByRole(AriaRole.Spinbutton, new() { Name = "起始值" });
        await inspector.GetByRole(AriaRole.Combobox, new() { Name = "列表样式" }).SelectOptionAsync("upper-roman");
        await start.FillAsync("-3");
        await Assertions.Expect(page.Locator("#ranked")).ToHaveAttributeAsync("start", "-3");
        await start.FillAsync("7");
        await inspector.GetByText("反转顺序", new() { Exact = true }).ClickAsync();
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "无序", Exact = true }).ClickAsync();
        await Assertions.Expect(start).ToBeHiddenAsync();
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "顺序", Exact = true }).ClickAsync();
        await Assertions.Expect(start).ToHaveValueAsync("7");
        await CaptureEditorAsync(page, "list-parent", "settings");
        await inspector.GetByRole(AriaRole.Tab, new() { Name = "样式", Exact = true }).ClickAsync();
        var checkmarks = inspector.GetByRole(AriaRole.Button, new() { Name = "复选标记", Exact = true });
        await checkmarks.ClickAsync();
        await Assertions.Expect(checkmarks).ToHaveAttributeAsync("aria-current", "true");
        await Assertions.Expect(page.Locator("#ranked")).ToHaveClassAsync(new Regex("is-style-checkmark-list"));
        var settings = inspector.GetByRole(AriaRole.Tab, new() { Name = "设置", Exact = true });
        await settings.ClickAsync();
        await inspector.Locator("summary").GetByText("高级", new() { Exact = true }).ClickAsync();
        await inspector.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
        var review = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 列表 样式" });
        await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync(["字号"]);
        var baseline = JsonNode.Parse(await (await page.APIRequest.GetAsync("/api/v1/admin/themes/active/block-styles")).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{baseline["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        var front = await session.Context.NewPageAsync();
        try
        {
            await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
            await SaveSiteChangesAsync(page);
            await front.GotoAsync(await PermalinkAsync(page, id));
            var list = front.Locator("ol#ranked");
            await Assertions.Expect(list).ToHaveAttributeAsync("reversed", "");
            await Assertions.Expect(list).ToHaveCSSAsync("list-style-type", "upper-roman");
            await Assertions.Expect(list).ToHaveAttributeAsync("start", "7");
            await Assertions.Expect(list.Locator(":scope > li")).ToHaveTextAsync(["第一项", "第一项", "第二项", ""]);
            await Assertions.Expect(front.Locator("ul#plain-list")).ToHaveCSSAsync("font-size", "21px");
            await Assertions.Expect(front.Locator("#raw-list")).Not.ToHaveCSSAsync("font-size", "21px");
        }
        finally
        {
            await front.CloseAsync();
            await RestoreThemeSettingsAsync(page, themeUrl, previous);
        }
    }

    private static async Task CheckQuoteAsync(AdminSession session, long imageId)
    {
        var page = session.Page;
        IPage? front = null;
        var failed = false;
        try
        {
            var id = await page.EvaluateAsync<long>(
                """
                async () => {
                  const ctx = JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
                  const response = await fetch(ctx.apiBase+'/content/post', {method:'POST',
                    headers:{'Content-Type':'application/json',[ctx.csrf.header]:ctx.csrf.token},
                    body:JSON.stringify({title:'引用与出处',status:'published',body:{v:1,blocks:[
                      {type:'core/quote',attrs:{anchor:'sample-quote',text:'引用首段',customBlockGap:'18px',
                        customFontSize:'23px',minHeight:'240px',customPaddingTop:'12px',customPaddingRight:'16px',
                        customPaddingBottom:'20px',customPaddingLeft:'24px'},children:[
                        {type:'core/paragraph',attrs:{text:'引用第二段'}},
                        {type:'core/list',children:[{type:'core/list-item',attrs:{text:'引用子项'}}]}]},
                      {type:'core/paragraph',attrs:{text:'引用外正文'}},
                      {type:'core/quote',attrs:{anchor:'empty-quote',text:'第二个引用'}},
                      {type:'core/html',attrs:{html:'<blockquote id="raw-quote"><a href="/raw">手写引用</a><h2>手写标题</h2></blockquote>'}},
                      {type:'core/quote',attrs:{anchor:'limited-quote',allowedBlocks:['core/paragraph']},children:[
                        {type:'core/heading',attrs:{level:3,text:'既有标题'}},
                        {type:'core/code',attrs:{text:'已有代码'}},
                        {type:'core/list',children:[{type:'core/list-item',attrs:{text:'孙级列表项'}}]}]},
                      {type:'core/quote',attrs:{anchor:'element-quote',elements:{
                        link:{color:{text:'#123456'},':hover':{color:{text:'#abcdef'}}},
                        heading:{color:{text:'#664422',gradient:'linear-gradient(120deg,#123456,#abcdef)'}},
                        h2:{color:{background:'#ff0000'}}}},children:[
                        {type:'core/paragraph',attrs:{text:'<a href="/inside">普通链接</a>'}},
                        {type:'core/heading',attrs:{level:2,text:'二级标题'}},
                        {type:'core/heading',attrs:{level:3,text:'三级标题'}},
                        {type:'core/buttons',children:[{type:'core/button',attrs:{text:'按钮链接',url:'/button'}}]}]},
                      {type:'core/quote',attrs:{anchor:'contrast-quote',customBackgroundColor:'#ffffff',elements:{link:{color:{text:'#eeeeee'}}}},
                        children:[{type:'core/paragraph',attrs:{text:'<a href="/contrast">浅色链接</a>'}}]},
                      {type:'core/paragraph',attrs:{anchor:'inline-image-p',text:'插图替换'}},
                      {type:'core/quote',attrs:{anchor:'image-cite',text:'用图作出处',citation:'替换',citationFormat:'html'}},
                      {type:'core/code',attrs:{anchor:'inline-image-code',text:'替换'}},
                      {type:'core/paragraph',attrs:{anchor:'inline-math-p',text:'x^2'}},
                      {type:'core/code',attrs:{anchor:'inline-math-code',text:'a+b'}},
                      {type:'core/quote',attrs:{anchor:'inline-math-cite',text:'有公式的出处',citation:'x',citationFormat:'html'}},
                      {type:'core/paragraph',attrs:{anchor:'footnote-p',text:'正文脚注'}},
                      {type:'core/quote',attrs:{anchor:'footnote-cite',text:'带脚注的引文',citation:'出处脚注',citationFormat:'html'}}]}})});
                  if(!response.ok) throw Error(await response.text());
                  return (await response.json()).id;
                }
                """);
            await page.GotoAsync($"/admin/content/post/{id}?editor=block");
            await OpenBlockPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 0);
            var toolbar = page.Locator(".npe-wbt");
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "对齐", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^宽幅") }).ClickAsync();
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "对齐文本", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^右对齐文字") }).ClickAsync();
            var quote = page.Locator(".npe-doc #sample-quote");
            await Assertions.Expect(quote).ToHaveClassAsync(new Regex("alignwide"));
            await Assertions.Expect(quote).ToHaveClassAsync(new Regex("has-text-align-right"));
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "添加引文", Exact = true }).ClickAsync();
            var cite = quote.Locator("cite[contenteditable=true]");
            await Assertions.Expect(cite).ToBeFocusedAsync();
            Assert.True(await cite.EvaluateAsync<bool>("el => el.contains(el.ownerDocument.getSelection().anchorNode)"), "原生文字插入点应位于引文内。");
            const string author = "示例作者 <甲> & 乙";
            await page.Keyboard.InsertTextAsync(author);
            await Assertions.Expect(cite).ToHaveTextAsync(author);
            await CaptureEditorAsync(page, "quote", "citation");
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "移除引文", Exact = true }).ClickAsync();
            await Assertions.Expect(cite).ToBeHiddenAsync();
            await page.Keyboard.PressAsync("ControlOrMeta+z");
            await Assertions.Expect(cite).ToHaveTextAsync(author);
            await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("ControlOrMeta+s"),
                r => r.Request.Method == "PUT" && new Uri(r.Url).AbsolutePath == $"/api/v1/content/post/{id}");
            var saved = BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 0);
            Assert.Equal("html", saved["citationFormat"]!.GetValue<string>());
            Assert.Equal(author, System.Net.WebUtility.HtmlDecode(saved["citation"]!.GetValue<string>()));
            Assert.Equal("right", saved["textAlign"]!.GetValue<string>());
            await page.ReloadAsync();
            await Assertions.Expect(quote.Locator("cite")).ToHaveTextAsync(author);
            // 引文工具栏操作原生引文选区，不能改变父引用或其子段落。
            await cite.ClickAsync();
            await MoveEditorCaretAsync(page, "Home");
            for (var i = 0; i < "示例作者".Length; i++)
                await page.Keyboard.PressAsync("Shift+ArrowRight");
            Assert.Equal("示例作者", await cite.EvaluateAsync<string>("el => el.ownerDocument.getSelection().toString()"));
            var formats = page.Locator(".npe-quote-format-toolbar");
            await formats.GetByRole(AriaRole.Button, new() { Name = "粗体", Exact = true }).ClickAsync();
            await Assertions.Expect(cite.Locator("strong")).ToHaveTextAsync("示例作者");
            await CaptureEditorAsync(page, "quote", "format-toolbar");
            await page.Keyboard.PressAsync("ControlOrMeta+k");
            var addressInput = page.Locator(".npe-wlink[role=dialog] .npe-wlink__input");
            await addressInput.FillAsync("https://example.test/author");
            var newTab = page.Locator(".npe-wlink[role=dialog] .npe-wlink__toggle");
            await newTab.ClickAsync();
            await Assertions.Expect(newTab.Locator("input")).ToBeCheckedAsync();
            await addressInput.PressAsync("Enter");
            await Assertions.Expect(cite.Locator("a")).ToHaveTextAsync("示例作者");
            await Assertions.Expect(cite.Locator("a")).ToHaveAttributeAsync("target", "_blank");
            await OpenBlockPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 2);
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "添加引文", Exact = true }).ClickAsync();
            await formats.GetByRole(AriaRole.Button, new() { Name = "链接", Exact = true }).ClickAsync();
            await addressInput.FillAsync("https://example.test/empty");
            await addressInput.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#empty-quote cite a")).ToHaveTextAsync("https://example.test/empty");
            await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("ControlOrMeta+s"),
                r => r.Request.Method == "PUT" && new Uri(r.Url).AbsolutePath == $"/api/v1/content/post/{id}");
            front = await session.Context.NewPageAsync();
            await front.GotoAsync(await PermalinkAsync(page, id));
            var published = front.Locator("blockquote#sample-quote.alignwide.has-text-align-right");
            await Assertions.Expect(published.Locator(":scope > *")).ToHaveTextAsync(["引用首段", "引用第二段", "引用子项", author]);
            await Assertions.Expect(published.Locator("cite:last-child")).ToHaveTextAsync(author);
            await Assertions.Expect(published.Locator("cite a > strong")).ToHaveTextAsync("示例作者");
            await Assertions.Expect(published.Locator("cite a")).ToHaveAttributeAsync("target", "_blank");
            await Assertions.Expect(published.Locator("cite a")).ToHaveAttributeAsync("rel", new Regex(@"\bnoopener\b"));
            await Assertions.Expect(front.Locator("#empty-quote cite a")).ToHaveAttributeAsync("href", "https://example.test/empty");
            // 子场景各自拥有目标区块；集中收集失败，避免颜色入口遮住后续语言、图片、公式与脚注检查。
            var failures = new List<Exception>();
            (string Name, Func<Task> Run)[] stages =
            [
                ("quote-appearance", () => CheckQuoteAppearanceAsync(page, front)),
                ("quote-allowed-blocks", () => CheckAllowedBlocksAsync(page, front, id)),
                ("quote-background", () => CheckQuoteBackgroundAsync(page, front, imageId)),
                ("quote-elements", () => CheckQuoteElementsAsync(page, front, id)),
                ("inline-language", () => CheckInlineLanguageAsync(page, front, id)),
                ("inline-image", () => CheckInlineImageAsync(page, front, id, imageId)),
                ("inline-math", () => CheckInlineMathAsync(page, front, id)),
                ("footnotes", () => CheckFootnotesAsync(page, front, id)),
            ];
            foreach (var stage in stages)
            {
                try
                {
                    await stage.Run();
                }
                catch (Exception exception)
                {
                    failures.Add(new InvalidOperationException(stage.Name, exception));
                    Console.WriteLine($"引用子场景失败：{stage.Name}（{exception.GetType().Name}）");
                    await CaptureQuoteFailureAsync(page, stage.Name);
                    // 重新加载已保存的同篇文章，清掉失败子场景遗留的菜单和局部 DOM 状态。
                    await page.ReloadAsync();
                    await front.ReloadAsync();
                }
            }
            if (failures.Count > 0)
            {
                throw new AggregateException("引用子场景集中检查失败", failures);
            }
        }
        catch
        {
            failed = true;
            await CaptureQuoteFailureAsync(page);
            throw;
        }
        finally
        {
            if (front is not null)
            {
                try
                {
                    await front.CloseAsync();
                }
                catch (Exception exception) when (failed)
                {
                    Console.WriteLine($"引用失败后关闭前台页失败：{exception.GetType().Name}");
                }
            }
        }
    }

    /// <summary>只读取失败时的正文结构、焦点及原生选区；诊断异常不能替换原始失败。</summary>
    /// <param name="page">失败现场的编辑页。</param>
    /// <param name="stage">子场景证据名，防止多个失败截图相互覆盖。</param>
    private static async Task CaptureQuoteFailureAsync(IPage page, string stage = "failure")
    {
        try
        {
            var summary = await page.EvaluateAsync<string>(
                """
                () => {
                  const root = document.querySelector('.npe-doc');
                  const describe = node => {
                    if (!node) return null;
                    const path = [];
                    let current = node;
                    while (current && current !== root && path.length < 24) {
                      const parent = current.parentNode;
                      if (!parent) break;
                      path.unshift(Array.prototype.indexOf.call(parent.childNodes, current));
                      current = parent;
                    }
                    return { node: node.nodeName, inBody: !!root?.contains(node),
                      path: current === root ? path : null,
                      textLength: node.textContent?.length ?? 0 };
                  };
                  const selection = document.getSelection();
                  const nodes = root ? [root, ...root.querySelectorAll('*')] : [];
                  return JSON.stringify({
                    focus: describe(document.activeElement),
                    selection: selection ? { anchor: describe(selection.anchorNode),
                      anchorOffset: selection.anchorOffset, focus: describe(selection.focusNode),
                      focusOffset: selection.focusOffset, collapsed: selection.isCollapsed,
                      rangeCount: selection.rangeCount } : null,
                    bodyNodeCount: nodes.length,
                    body: nodes.slice(0, 200).map(node => ({ ...describe(node),
                      editable: node.getAttribute('contenteditable'), childCount: node.childNodes.length }))
                  });
                }
                """);
            Console.WriteLine($"引用失败 DOM 摘要（正文最多 200 节点，不含文本或认证数据）：{summary}");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"引用失败 DOM 摘要采集失败：{exception.GetType().Name}");
        }

        try
        {
            await CaptureEditorAsync(page, "quote", stage);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"引用失败截图采集失败：{exception.GetType().Name}");
        }
    }

    private static async Task CheckFootnotesAsync(IPage page, IPage front, long id)
    {
        var paragraph = page.Locator("#footnote-p");
        var cite = page.Locator("#footnote-cite cite[contenteditable=true]");
        var list = page.Locator(".npe-footnotes");
        var notes = list.Locator("li:has([data-footnote-editable])");
        async Task<string> AddAsync(ILocator target, ILocator toolbar, string note)
        {
            await SelectInlineTextAsync(target, collapseAtEnd: true);
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "更多", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "脚注", Exact = true }).ClickAsync();
            var reference = target.Locator("sup.fn");
            await Assertions.Expect(reference).ToBeVisibleAsync();
            var id = (await reference.GetAttributeAsync("data-fn"))!;
            var input = list.Locator($"[id='{id}'][contenteditable=true]");
            await Assertions.Expect(input).ToBeFocusedAsync();
            await page.Keyboard.InsertTextAsync(note);
            await Assertions.Expect(input).ToHaveTextAsync(note);
            return id;
        }
        var first = await AddAsync(paragraph, page.Locator(".npe-wbt"), "脚注甲");
        var second = await AddAsync(cite, page.Locator(".npe-quote-format-toolbar"), "脚注乙");
        await Assertions.Expect(notes).ToHaveCountAsync(2);
        await UpdateAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(paragraph.Locator("sup.fn")).ToHaveTextAsync("1");
        await Assertions.Expect(cite.Locator("sup.fn")).ToHaveTextAsync("2");
        await front.ReloadAsync();
        await front.Locator("#footnote-cite cite sup a").ClickAsync();
        Assert.Equal("#" + second, new Uri(front.Url).Fragment);
        await front.Locator($"li[id='{second}'] a").ClickAsync();
        Assert.Equal("#" + second + "-link", new Uri(front.Url).Fragment);
        await CaptureEditorAsync(front, "footnotes", "published");

        await list.Locator($"a[href='#{first}-link']").ClickAsync();
        await page.Keyboard.PressAsync("Backspace");
        await Assertions.Expect(paragraph.Locator("sup.fn")).ToHaveCountAsync(0);
        await Assertions.Expect(cite.Locator("sup.fn")).ToHaveTextAsync("1");
        await Assertions.Expect(notes).ToHaveCountAsync(1);
        await UndoEditorAsync(page);
        await Assertions.Expect(list.Locator($"[id='{first}']")).ToHaveTextAsync("脚注甲");
        await Assertions.Expect(cite.Locator("sup.fn")).ToHaveTextAsync("2");
        foreach (var footnote in new[] { first, second })
        {
            await list.Locator($"a[href='#{footnote}-link']").ClickAsync();
            await page.Keyboard.PressAsync("Backspace");
        }
        await Assertions.Expect(notes).ToHaveCountAsync(0);
        await Assertions.Expect(list).ToHaveClassAsync(new Regex(@"\bis-empty-footnotes\b"));
        await UpdateAsync(page);
        var saved = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        var tail = saved["blocks"]!.AsArray().Last()!;
        Assert.Equal("core/footnotes", tail["type"]!.GetValue<string>());
        Assert.Empty(tail["attrs"]!["notes"]!.AsArray());
        await front.ReloadAsync();
        await Assertions.Expect(front.Locator(".np-block-footnotes")).ToHaveCountAsync(0);
    }

    /// <summary>在实际编辑目标内选择原生文字范围，避免视口滚动后的默认点击落在相邻区块。</summary>
    private static Task<string> SelectInlineTextAsync(ILocator target, bool collapseAtEnd = false) =>
        target.EvaluateAsync<string>("""
            (element, collapseAtEnd) => {
              element.scrollIntoView({ block: 'center', inline: 'nearest' });
              element.closest('[contenteditable=true]').focus({ preventScroll: true });
              const selection = element.ownerDocument.getSelection();
              selection.selectAllChildren(element);
              if (collapseAtEnd) selection.collapseToEnd();
              return selection.toString();
            }
            """, collapseAtEnd);

    private static async Task CheckInlineMathAsync(IPage page, IPage front, long id)
    {
        var bar = page.Locator(".npe-wbt");
        var paragraph = page.Locator("#inline-math-p");
        var code = page.Locator("#inline-math-code");
        var cite = page.Locator("#inline-math-cite cite[contenteditable=true]");
        var popup = page.GetByRole(AriaRole.Dialog, new() { Name = "LaTeX 数学语法" });
        var source = popup.GetByRole(AriaRole.Textbox);
        async Task ConvertAsync(ILocator target, ILocator toolbar)
        {
            Assert.NotEmpty(await SelectInlineTextAsync(target));
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "更多", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "数学", Exact = true }).ClickAsync();
            await Assertions.Expect(source).ToBeVisibleAsync();
        }
        await ConvertAsync(paragraph, bar);
        await Assertions.Expect(paragraph.Locator("math msup")).ToHaveCountAsync(1);
        await source.FillAsync(@"\frac{");
        await Assertions.Expect(popup.Locator("[role=alert]")).ToBeVisibleAsync();
        await Assertions.Expect(paragraph.Locator("math")).ToHaveAttributeAsync("data-latex", "x^2");
        await CaptureEditorAsync(page, "inline-math", "error");
        await source.FillAsync(@"\frac{1}{2}");
        await Assertions.Expect(paragraph.Locator("mfrac")).ToHaveCountAsync(1);
        await source.PressAsync("Enter");
        await Assertions.Expect(popup).ToHaveCountAsync(0);
        await ConvertAsync(code, bar);
        await Assertions.Expect(source).ToHaveValueAsync("a+b");
        await source.PressAsync("Enter");
        await ConvertAsync(cite, page.Locator(".npe-quote-format-toolbar"));
        await source.FillAsync("x^3");
        await Assertions.Expect(cite.Locator("msup")).ToHaveCountAsync(1);
        await source.PressAsync("Enter");
        await UpdateAsync(page);
        var attrs = BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 11);
        Assert.Equal("a+b", attrs["text"]!.GetValue<string>());
        await page.ReloadAsync();
        await Assertions.Expect(cite.Locator("math")).ToHaveAttributeAsync("data-latex", "x^3");
        await front.ReloadAsync();
        await Assertions.Expect(front.Locator("#inline-math-p mfrac")).ToHaveCountAsync(1);
        await Assertions.Expect(front.Locator("#inline-math-code math")).ToHaveAttributeAsync("data-latex", "a+b");
        await Assertions.Expect(front.Locator("#inline-math-cite cite math")).ToHaveAttributeAsync("data-latex", "x^3");
    }

    private static async Task CheckInlineImageAsync(IPage page, IPage front, long id, long imageId)
    {
        var paragraph = page.Locator(".npe-doc #inline-image-p");
        var cite = page.Locator("#image-cite cite[contenteditable=true]");
        var code = page.Locator(".npe-doc #inline-image-code");
        var bar = page.Locator(".npe-wbt");
        var picker = page.Locator("dialog.np-picker[open]");
        async Task OpenPickerAsync(ILocator toolbar)
        {
            await toolbar.GetByRole(AriaRole.Button, new() { Name = "更多", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "内联图片", Exact = true }).ClickAsync();
            await Assertions.Expect(picker).ToBeVisibleAsync();
        }
        async Task InsertAsync(ILocator target, ILocator toolbar)
        {
            await target.ClickAsync();
            await MoveEditorCaretAsync(page, "End");
            await page.Keyboard.PressAsync("Shift+ArrowLeft");
            await page.Keyboard.PressAsync("Shift+ArrowLeft");
            Assert.Equal("替换", await page.EvaluateAsync<string>("() => getSelection().toString()"));
            await OpenPickerAsync(toolbar);
            await picker.Locator($"button[data-np-picker-id='{imageId}']").ClickAsync();
            await picker.Locator(".np-picker__confirm, .np-btn--primary").Last.ClickAsync();
            await Assertions.Expect(target.Locator("img[src]")).ToHaveClassAsync(new Regex($"wp-image-{imageId}"));
        }
        await paragraph.ClickAsync();
        await MoveEditorCaretAsync(page, "Home");
        await MoveEditorCaretAsync(page, "Shift+End");
        await OpenPickerAsync(bar);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(paragraph).ToHaveTextAsync("插图替换");
        await InsertAsync(paragraph, bar);
        var image = paragraph.Locator("img[src]");
        await image.ClickAsync();
        var edit = page.Locator("form.npe-inline-image");
        await edit.GetByRole(AriaRole.Spinbutton, new() { Name = "宽度" }).FillAsync("84");
        await edit.GetByRole(AriaRole.Textbox, new() { Name = "替代文本" }).FillAsync("山景");
        await CaptureEditorAsync(page, "inline-image", "settings");
        await edit.GetByRole(AriaRole.Button, new() { Name = "应用" }).ClickAsync();
        await Assertions.Expect(image).ToHaveAttributeAsync("alt", "山景");
        await Assertions.Expect(image).ToHaveCSSAsync("width", "84px");
        await InsertAsync(cite, page.Locator(".npe-quote-format-toolbar"));
        await InsertAsync(code, bar);
        await UpdateAsync(page);
        var body = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        Assert.Equal("", BlockAttrs(body, 9)["text"]?.GetValue<string>() ?? "");
        Assert.Contains("wp-image-", BlockAttrs(body, 9)["formattedText"]!.GetValue<string>(), StringComparison.Ordinal);
        await page.ReloadAsync();
        await Assertions.Expect(cite.Locator("img[src]")).ToBeVisibleAsync();
        await front.ReloadAsync();
        await Assertions.Expect(front.Locator("#inline-image-p img")).ToHaveCSSAsync("width", "84px");
        await Assertions.Expect(front.Locator("#image-cite cite img")).ToHaveCountAsync(1);
        await Assertions.Expect(front.Locator("#inline-image-code code img")).ToHaveCountAsync(1);
        await image.ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Backspace");
        await Assertions.Expect(image).ToHaveCountAsync(0);
        await UndoEditorAsync(page);
        await Assertions.Expect(image).ToHaveAttributeAsync("alt", "山景");
        await Assertions.Expect(image).ToHaveCSSAsync("width", "84px");
    }

    private static async Task CheckInlineLanguageAsync(IPage page, IPage front, long id)
    {
        var paragraph = page.Locator(".npe-doc > p").Filter(new() { HasText = "引用外正文" });
        var cite = page.Locator("#sample-quote cite[contenteditable=true]");
        var toolbar = page.Locator(".npe-wbt");
        var citationToolbar = page.Locator(".npe-quote-format-toolbar");
        async Task PickAsync(ILocator bar, string name)
        {
            await bar.GetByRole(AriaRole.Button, new() { Name = "更多", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = name, Exact = true }).ClickAsync();
        }
        async Task LanguageAsync(ILocator bar, string language, string direction)
        {
            await PickAsync(bar, "语言");
            var popup = page.GetByRole(AriaRole.Dialog, new() { Name = "语言", Exact = true });
            await popup.GetByRole(AriaRole.Textbox, new() { Name = "语言" }).FillAsync(language);
            await popup.GetByRole(AriaRole.Combobox, new() { Name = "文本方向" }).SelectOptionAsync(direction);
            await CaptureEditorAsync(page, "inline-language", direction);
            await popup.GetByRole(AriaRole.Button, new() { Name = "应用" }).ClickAsync();
        }
        Assert.Equal("引用外正文", await SelectInlineTextAsync(paragraph));
        await PickAsync(toolbar, "键盘输入");
        await Assertions.Expect(paragraph.Locator("kbd")).ToHaveTextAsync("引用外正文");
        await LanguageAsync(toolbar, "fr", "rtl");
        await Assertions.Expect(paragraph.Locator("bdo[lang=fr][dir=rtl]")).ToHaveTextAsync("引用外正文");
        await PickAsync(toolbar, "语言");
        await Assertions.Expect(paragraph.Locator("bdo")).ToHaveCountAsync(0);
        await Assertions.Expect(paragraph.Locator("kbd")).ToHaveTextAsync("引用外正文");
        await UndoEditorAsync(page);
        await Assertions.Expect(paragraph.Locator("bdo[lang=fr]")).ToHaveTextAsync("引用外正文");

        await SelectInlineTextAsync(cite, collapseAtEnd: true);
        await page.Keyboard.PressAsync("Shift+ArrowLeft");
        await PickAsync(citationToolbar, "键盘输入");
        await Assertions.Expect(cite.Locator("kbd")).ToHaveTextAsync("乙");
        await LanguageAsync(citationToolbar, "zh-Hans", "ltr");
        await UpdateAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(paragraph.Locator("bdo[lang=fr][dir=rtl]")).ToHaveTextAsync("引用外正文");
        await Assertions.Expect(cite.Locator("bdo[lang=zh-Hans][dir=ltr]")).ToHaveTextAsync("乙");
        await front.ReloadAsync();
        await Assertions.Expect(front.Locator("p bdo[lang=fr]")).ToHaveTextAsync("引用外正文");
        await Assertions.Expect(front.Locator("#sample-quote cite kbd")).ToHaveTextAsync("乙");
        await Assertions.Expect(front.Locator("#sample-quote cite bdo[dir=ltr]")).ToHaveTextAsync("乙");
        var saved = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        Assert.Contains("<kbd>", BlockAttrs(saved, 1)["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private static async Task CheckQuoteElementsAsync(IPage page, IPage front, long id)
    {
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 5);
        var quote = page.Locator("#element-quote");
        static async Task CheckChildrenAsync(ILocator block)
        {
            var link = block.Locator("p a");
            await block.Locator("h3").HoverAsync();
            await Assertions.Expect(link).ToHaveCSSAsync("color", "rgb(18, 52, 86)");
            await link.HoverAsync();
            await Assertions.Expect(link).ToHaveCSSAsync("color", "rgb(171, 205, 239)");
            var button = block.Locator(".np-button");
            await button.HoverAsync();
            await Assertions.Expect(button).Not.ToHaveCSSAsync("color", "rgb(171, 205, 239)");
            await Assertions.Expect(block.Locator("h2")).ToHaveCSSAsync("background-color", "rgb(255, 0, 0)");
            var gradient = await block.Locator("h3").EvaluateAsync<string>("el => getComputedStyle(el).backgroundImage");
            Assert.Contains("linear-gradient(120deg", gradient, StringComparison.Ordinal);
            await Assertions.Expect(block.Locator("h2")).ToHaveCSSAsync("background-image", gradient);
        }
        await CheckChildrenAsync(quote);
        await CheckChildrenAsync(front.Locator("#element-quote"));
        var elements = page.Locator(".npe-elements");
        await elements.GetByRole(AriaRole.Button, new() { Name = "链接", Exact = true }).ClickAsync();
        var palette = page.GetByRole(AriaRole.Dialog, new() { Name = "链接", Exact = true });
        await palette.GetByRole(AriaRole.Tab, new() { Name = "光标悬停" }).ClickAsync();
        await CaptureEditorAsync(page, "quote-elements", "link-hover");
        await palette.GetByRole(AriaRole.Tab, new() { Name = "默认" }).ClickAsync();
        await palette.GetByRole(AriaRole.Button, new() { Name = "清除", Exact = true }).ClickAsync();
        await Assertions.Expect(quote).Not.ToHaveClassAsync(new Regex(@"\bhas-link-color\b"));
        await quote.Locator("p a").HoverAsync();
        await Assertions.Expect(quote.Locator("p a")).ToHaveCSSAsync("color", "rgb(171, 205, 239)");
        await palette.Locator(".npe-color-palette__preview").ClickAsync();
        var hex = page.GetByRole(AriaRole.Textbox, new() { Name = "十六进制颜色" });
        await hex.FillAsync("123456");
        await Assertions.Expect(quote).ToHaveClassAsync(new Regex(@"\bhas-link-color\b"));
        await hex.PressAsync("Escape");
        await page.Keyboard.PressAsync("Escape");
        await elements.GetByRole(AriaRole.Button, new() { Name = "H2", Exact = true }).ClickAsync();
        var h2Panel = page.GetByRole(AriaRole.Dialog, new() { Name = "H2", Exact = true });
        await h2Panel.GetByRole(AriaRole.Tab, new() { Name = "梯度" }).ClickAsync();
        await CaptureEditorAsync(page, "quote-elements", "h2-gradient");
        await page.Keyboard.PressAsync("Escape");
        var advanced = await OpenAdvancedAsync(page);
        await advanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
        var review = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 引用 样式" });
        await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync(["链接颜色", "Text"]);
        await review.GetByRole(AriaRole.Checkbox, new() { Name = "Text", Exact = true }).UncheckAsync();
        await CaptureEditorAsync(page, "quote-elements", "review");
        var baseline = JsonNode.Parse(await (await page.APIRequest.GetAsync("/api/v1/admin/themes/active/block-styles")).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{baseline["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        try
        {
            await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
            await SaveSiteChangesAsync(page);
            var saved = BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 5)["elements"]!;
            Assert.Null(saved["link"]!["color"]);
            Assert.Equal("#abcdef", saved["link"]![":hover"]!["color"]!["text"]!.GetValue<string>());
            Assert.Equal("#664422", saved["heading"]!["color"]!["text"]!.GetValue<string>());
            await front.ReloadAsync();
            await CheckChildrenAsync(front.Locator("#element-quote"));
            await Assertions.Expect(front.Locator("#sample-quote cite a")).ToHaveCSSAsync("color", "rgb(18, 52, 86)");
            await Assertions.Expect(front.Locator("#raw-quote a")).Not.ToHaveCSSAsync("color", "rgb(18, 52, 86)");
            await Assertions.Expect(front.Locator("#limited-quote h3")).Not.ToHaveCSSAsync("color", "rgb(102, 68, 34)");
            await page.ReloadAsync();
            await CheckChildrenAsync(quote);
            await Assertions.Expect(quote).Not.ToHaveClassAsync(new Regex(@"\bhas-link-color\b"));
            await OpenBlockPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 6);
            var warning = elements.GetByRole(AriaRole.Button, new() { Name = "低对比度" });
            await warning.ClickAsync();
            await Assertions.Expect(palette).ToContainTextAsync("该链接颜色与背景的对比度较差。考虑增加对比度。");
            var defaultBounds = await palette.GetByRole(AriaRole.Tab, new() { Name = "默认" }).BoundingBoxAsync();
            Assert.NotNull(defaultBounds);
            Assert.InRange(defaultBounds.Height, 47, 49);
            await CaptureEditorAsync(page, "quote-elements", "low-contrast");
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(warning).ToBeFocusedAsync();
        }
        finally
        {
            await RestoreThemeSettingsAsync(page, themeUrl, previous);
        }
    }

    private static async Task CheckQuoteBackgroundAsync(IPage page, IPage front, long imageId)
    {
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 2);
        var target = page.Locator("#empty-quote");
        var row = page.Locator(".npe-background-image");
        await row.GetByRole(AriaRole.Button, new() { Name = "图片 未选择背景图片" }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "打开媒体库" }).ClickAsync();
        var picker = page.Locator("dialog.np-picker[open]");
        await picker.Locator($"button[data-np-picker-id='{imageId}']").ClickAsync();
        await picker.Locator(".np-picker__confirm, .np-btn--primary").Last.ClickAsync();
        await Assertions.Expect(picker).ToHaveCountAsync(0);
        var url = await target.EvaluateAsync<string>("el => getComputedStyle(el).backgroundImage");
        Assert.Contains("/media/", url, StringComparison.Ordinal);
        await Assertions.Expect(target).ToHaveCSSAsync("background-size", "cover");
        await Assertions.Expect(target).ToHaveCSSAsync("background-position", "0% 0%");
        await row.GetByRole(AriaRole.Button, new() { Name = "背景尺寸、位置和重复选项。" }).ClickAsync();
        var options = page.Locator(".npe-background-image__popover");
        await options.GetByRole(AriaRole.Radio, new() { Name = "平铺" }).CheckAsync();
        await options.GetByLabel("背景图片宽度", new() { Exact = true }).FillAsync("180");
        await options.GetByRole(AriaRole.Spinbutton, new() { Name = "焦点左侧位置" }).FillAsync("20");
        await options.GetByRole(AriaRole.Spinbutton, new() { Name = "焦点顶部位置" }).FillAsync("30");
        await options.GetByText("固定背景", new() { Exact = true }).ClickAsync();
        await options.GetByText("重复", new() { Exact = true }).ClickAsync();
        await Assertions.Expect(target).ToHaveCSSAsync("background-size", "180px auto");
        await Assertions.Expect(target).ToHaveCSSAsync("background-position", "20% 30%");
        await Assertions.Expect(target).ToHaveCSSAsync("background-repeat", "no-repeat");
        await Assertions.Expect(target).ToHaveCSSAsync("background-attachment", "fixed");
        await Assertions.Expect(options).ToHaveCSSAsync("width", "260px");
        await Assertions.Expect(options.Locator(".npe-background-image__preview > span")).ToHaveCSSAsync("width", "40px");
        await CaptureEditorAsync(page, "quote-background", "options");
        var attachment = options.Locator(".npe-background-image__attachment");
        await attachment.ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "打开媒体库" }).ClickAsync();
        await picker.Locator($"button[data-np-picker-id]:not([data-np-picker-id='{imageId}'])").First.ClickAsync();
        await picker.Locator(".np-picker__confirm, .np-btn--primary").Last.ClickAsync();
        await Assertions.Expect(target).Not.ToHaveCSSAsync("background-image", url);
        var replacement = await target.EvaluateAsync<string>("el => getComputedStyle(el).backgroundImage");
        if (!await options.IsVisibleAsync())
            await row.GetByRole(AriaRole.Button, new() { Name = "背景尺寸、位置和重复选项。" }).ClickAsync();
        await attachment.ClickAsync();
        var upload = await page.RunAndWaitForFileChooserAsync(() => page.GetByRole(AriaRole.Menuitem, new() { Name = "上传", Exact = true }).ClickAsync());
        await upload.SetFilesAsync(new FilePayload { Name = "quote-background.png", MimeType = "image/png", Buffer = TestImage.Png(40, 30, (32, 64, 128)) });
        await Assertions.Expect(target).Not.ToHaveCSSAsync("background-image", replacement);
        if (await options.IsVisibleAsync())
            await page.Keyboard.PressAsync("Escape");
        await UndoEditorAsync(page);
        await Assertions.Expect(target).ToHaveCSSAsync("background-image", replacement);
        await UndoEditorAsync(page);
        await Assertions.Expect(target).ToHaveCSSAsync("background-image", url);
        await row.GetByRole(AriaRole.Button, new() { Name = "背景尺寸、位置和重复选项。" }).ClickAsync();
        await attachment.ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置", Exact = true }).ClickAsync();
        await Assertions.Expect(target).ToHaveCSSAsync("background-image", "none");
        await UndoEditorAsync(page);
        await Assertions.Expect(target).ToHaveCSSAsync("background-position", "20% 30%");
        await UpdateAsync(page);
        var advanced = await OpenAdvancedAsync(page);
        await advanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
        var review = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 引用 样式" });
        await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync(["Background Image", "Background Size"]);
        var image = JsonNode.Parse((await review.Locator("tbody tr").First.Locator("td").Last.TextContentAsync())!)!;
        Assert.Equal(imageId, image["id"]!.GetValue<long>());
        await CaptureEditorAsync(page, "quote-background", "review");
        await review.GetByRole(AriaRole.Checkbox, new() { Name = "Background Size", Exact = true }).UncheckAsync();
        var baseline = JsonNode.Parse(await (await page.APIRequest.GetAsync("/api/v1/admin/themes/active/block-styles")).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{baseline["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        try
        {
            await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
            await SaveSiteChangesAsync(page);
            await front.ReloadAsync();
            await Assertions.Expect(front.Locator("#sample-quote")).ToHaveCSSAsync("background-image", url);
            await Assertions.Expect(front.Locator("#sample-quote")).ToHaveCSSAsync("background-size", "cover");
            await Assertions.Expect(front.Locator("#empty-quote")).ToHaveCSSAsync("background-size", "180px auto");
            await Assertions.Expect(front.Locator("#empty-quote")).ToHaveCSSAsync("background-position", "20% 30%");
            await Assertions.Expect(front.Locator("#empty-quote")).ToHaveCSSAsync("background-attachment", "fixed");
            await Assertions.Expect(front.Locator("#raw-quote")).Not.ToHaveCSSAsync("background-image", url);
            await page.ReloadAsync();
            await Assertions.Expect(target).ToHaveCSSAsync("background-image", url);
        }
        finally
        {
            await RestoreThemeSettingsAsync(page, themeUrl, previous);
        }
    }

    private static async Task CheckAllowedBlocksAsync(IPage page, IPage front, long id)
    {
        await SelectTopLevelBlockAsync(page, 4);
        var advanced = await OpenAdvancedAsync(page);
        var manage = advanced.GetByRole(AriaRole.Button, new() { Name = "管理允许的区块", Exact = true });
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "管理允许的区块" });
        await manage.ClickAsync();
        var search = dialog.GetByRole(AriaRole.Searchbox, new() { Name = "搜索区块" });
        await Assertions.Expect(search).ToBeFocusedAsync();
        await Assertions.Expect(dialog.GetByRole(AriaRole.Checkbox, new() { Name = "列表项", Exact = true })).ToHaveCountAsync(0);
        await search.FillAsync("代码");
        var code = dialog.GetByRole(AriaRole.Checkbox, new() { Name = "代码", Exact = true });
        await code.CheckAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(manage).ToBeFocusedAsync();
        await manage.ClickAsync();
        await Assertions.Expect(code).Not.ToBeCheckedAsync();
        var viewport = page.ViewportSize!;
        await page.SetViewportSizeAsync(1440, 900);
        await dialog.EvaluateAsync("frame => Promise.all(frame.getAnimations().map(animation => animation.finished))");
        var desktop = await dialog.BoundingBoxAsync();
        Assert.NotNull(desktop);
        Assert.InRange(desktop.Width, 559, 561);
        Assert.InRange(desktop.Height, 629, 631);
        await CaptureEditorAsync(page, "quote-allowed", "desktop");
        try
        {
            await page.SetViewportSizeAsync(390, 844);
            await ReopenCompactBlockSettingsAsync(page);
            await OpenAdvancedAsync(page);
            await manage.ClickAsync();
            await Assertions.Expect(code).Not.ToBeCheckedAsync();
            await dialog.EvaluateAsync("frame => Promise.all(frame.getAnimations().map(animation => animation.finished))");
            var phone = await dialog.BoundingBoxAsync();
            Assert.NotNull(phone);
            Assert.InRange(phone.Width, 389, 391);
            Assert.InRange(phone.Height, 803, 805);
            Assert.InRange(phone.Y, 39, 41);
            await CaptureEditorAsync(page, "quote-allowed", "phone");
        }
        finally
        {
            await page.SetViewportSizeAsync(viewport.Width, viewport.Height);
        }
        var all = dialog.GetByRole(AriaRole.Checkbox, new() { Name = "全选", Exact = true });
        await all.CheckAsync();
        await all.UncheckAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await UpdateAsync(page);
        var saved = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        Assert.Empty(BlockAttrs(saved, 4)["allowedBlocks"]!.AsArray());
        await UndoEditorAsync(page);
        await UpdateAsync(page);
        saved = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        Assert.Equal("core/paragraph", Assert.Single(BlockAttrs(saved, 4)["allowedBlocks"]!.AsArray())!.GetValue<string>());
        await page.ReloadAsync();
        var quote = page.Locator("#limited-quote");
        await Assertions.Expect(quote.Locator("h3")).ToHaveTextAsync("既有标题");
        await Assertions.Expect(quote.Locator("pre")).ToHaveTextAsync("已有代码");
        await quote.EvaluateAsync(
            """
            quote => {
              const view = quote.pmViewDesc.spec.view, events = [], owner = quote.ownerDocument;
              const snapshot = () => {
                const selection = owner.getSelection();
                return { pm: view.state.selection.toJSON(), active: owner.activeElement?.className,
                  domInItem: [...quote.querySelectorAll('li p')].some(p => p.contains(selection?.anchorNode)),
                  domAnchorOffset: selection?.anchorOffset, domFocusOffset: selection?.focusOffset,
                  liCount: quote.querySelectorAll('li').length };
              };
              const capture = e => events.push({ kind: 'capture', event: e.type, key: e.key, ...snapshot() });
              const bubble = e => events.push({ kind: 'bubble', event: e.type, key: e.key, prevented: e.defaultPrevented, ...snapshot() });
              for (const type of ['keydown', 'keyup', 'selectionchange']) owner.addEventListener(type, capture, true);
              owner.addEventListener('keydown', bubble);
              const dispatch = view.dispatch;
              view.dispatch = function(tr) {
                const before = view.state;
                events.push({ kind: 'dispatch', steps: tr.steps.map(step => step.toJSON()), selection: tr.selection.toJSON() });
                try { return dispatch.call(view, tr); }
                finally { events.push({ kind: 'applied', changed: view.state !== before, ...snapshot() }); }
              };
              quote.__enterTrace = () => {
                for (const type of ['keydown', 'keyup', 'selectionchange']) owner.removeEventListener(type, capture, true);
                owner.removeEventListener('keydown', bubble); view.dispatch = dispatch;
                return JSON.stringify({ events, after: snapshot() });
              };
            }
            """);
        var itemText = quote.Locator("li p").First;
        try
        {
            await itemText.ClickAsync();
            await MoveEditorCaretAsync(page, "End");
            Assert.True(await itemText.EvaluateAsync<bool>("p => p.closest('.npe-doc').contains(document.activeElement) && p.contains(getSelection()?.anchorNode)"));
            await page.Keyboard.PressAsync("Enter");
            await Assertions.Expect(quote.Locator("li")).ToHaveCountAsync(2);
        }
        finally
        {
            var trace = await quote.EvaluateAsync<string>("quote => quote.__enterTrace()");
            var directory = Path.Combine(RepoPaths.Artifacts, "quote-enter-e2e", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "events.json"), trace);
        }
        await UpdateAsync(page);
        await front.ReloadAsync();
        await Assertions.Expect(front.Locator("#limited-quote h3")).ToHaveTextAsync("既有标题");
        await Assertions.Expect(front.Locator("#limited-quote pre")).ToHaveTextAsync("已有代码");
        await Assertions.Expect(front.Locator("#limited-quote li")).ToHaveCountAsync(2);
    }

    private static async Task CheckQuoteAppearanceAsync(IPage page, IPage front)
    {
        await SelectTopLevelBlockAsync(page, 2);
        var second = page.Locator("#empty-quote");
        await Assertions.Expect(second).Not.ToHaveClassAsync(new Regex("is-style-"));
        await Assertions.Expect(second).ToHaveCSSAsync("border-left-width", "2px");
        await Assertions.Expect(second).ToHaveCSSAsync("padding-left", "30px");
        await page.GetByRole(AriaRole.Radio, new() { Name = "朴素", Exact = true }).ClickAsync();
        await Assertions.Expect(second).ToHaveClassAsync(new Regex("is-style-plain"));
        await Assertions.Expect(second).ToHaveCSSAsync("border-left-width", "0px");
        await Assertions.Expect(second).ToHaveCSSAsync("padding-left", "0px");
        await CaptureEditorAsync(page, "quote-appearance", "plain");
        await page.GetByRole(AriaRole.Radio, new() { Name = "默认", Exact = true }).ClickAsync();
        await Assertions.Expect(second).ToHaveClassAsync(new Regex("is-style-default"));
        await Assertions.Expect(second).ToHaveCSSAsync("padding-left", "30px");
        await SelectTopLevelBlockAsync(page, 0);
        var advanced = await OpenAdvancedAsync(page);
        await advanced.GetByRole(AriaRole.Textbox, new() { Name = "额外 CSS" }).FillAsync("& cite { letter-spacing: 2px }");
        await Assertions.Expect(page.Locator("#sample-quote cite")).ToHaveCSSAsync("letter-spacing", "2px");
        await advanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
        var review = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 引用 样式" });
        await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync(["区块间距", "字号", "最小高度", "内边距"]);
        await Assertions.Expect(review.Locator("tbody tr").Nth(2).Locator("td").Nth(1)).ToHaveTextAsync("—");
        await CaptureEditorAsync(page, "quote-appearance", "review");
        var baseline = JsonNode.Parse(await (await page.APIRequest.GetAsync("/api/v1/admin/themes/active/block-styles")).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{baseline["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        try
        {
            await review.GetByRole(AriaRole.Checkbox, new() { Name = "内边距", Exact = true }).UncheckAsync();
            await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
            await SaveSiteChangesAsync(page);
            await front.ReloadAsync();
            var other = front.Locator("#empty-quote");
            await Assertions.Expect(other).ToHaveClassAsync(new Regex("is-style-default"));
            await Assertions.Expect(other).ToHaveCSSAsync("min-height", "240px");
            await Assertions.Expect(other).ToHaveCSSAsync("font-size", "23px");
            await Assertions.Expect(other.Locator("cite")).ToHaveCSSAsync("margin-top", "18px");
            await Assertions.Expect(other).ToHaveCSSAsync("padding-left", "30px");
            await Assertions.Expect(front.Locator("#sample-quote")).ToHaveClassAsync(new Regex("has-text-align-right"));
            await Assertions.Expect(front.Locator("#sample-quote")).ToHaveClassAsync(new Regex("alignwide"));
            await Assertions.Expect(front.Locator("#sample-quote cite")).ToHaveCSSAsync("letter-spacing", "2px");
            await Assertions.Expect(front.Locator("#raw-quote")).Not.ToHaveCSSAsync("min-height", "240px");
        }
        finally
        {
            await RestoreThemeSettingsAsync(page, themeUrl, previous);
        }
    }

    private static async Task CheckTextGlobalStylesAsync(AdminSession session)
    {
        var page = session.Page;
        const string rules = "letter-spacing: 2.5px; & strong { color: rgb(18, 52, 86); } @media (min-width: 600px) { & { word-spacing: 6px; } }";
        const string endpoint = "/api/v1/admin/themes/active/block-styles";
        var initial = JsonNode.Parse(await (await page.APIRequest.GetAsync(endpoint)).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{initial["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        var id = await page.EvaluateAsync<long>(
            """
            async css => {
              const ctx = JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const local = {customTextColor:'#234567',customBackgroundColor:'#ffcc00',customFontSize:'21px',
                lineHeight:'1.6',customMarginTop:'12px'};
              const response = await fetch(ctx.apiBase+'/content/post', {method:'POST',
                headers:{'Content-Type':'application/json',[ctx.csrf.header]:ctx.csrf.token},
                body:JSON.stringify({title:'文字区块全局样式',status:'published',body:{v:1,blocks:[
                  {type:'core/paragraph',attrs:{text:'参考段落',anchor:'sample-p',...local}},
                  {type:'core/heading',attrs:{text:'参考标题',anchor:'sample-h',...local}},
                  {type:'core/paragraph',attrs:{text:'继承段落',anchor:'plain-p'}},
                  {type:'core/heading',attrs:{text:'继承标题',anchor:'plain-h'}},
                  {type:'core/html',attrs:{html:'<p id="raw-p">原生段落</p>'}},
                  {type:'core/paragraph',attrs:{text:'排版示例',anchor:'type-p',...local,fontFamily:'body',fontWeight:'700',
                    fontStyle:'italic',textTransform:'uppercase',textDecoration:'underline',letterSpacing:'1.2px',align:'right',
                    padding:'20',customPaddingLeft:'5px',customGradient:'linear-gradient(120deg,#778899,#ffffff)',
                    border:{color:'#778899',width:'2px',style:'dashed'},borderRadius:{all:'4px'}}},
                  {type:'core/code',attrs:{text:'  <tag>\n\n &\t文字',language:'html',anchor:'code-anchor',
                    customFontSize:'21px',lineHeight:'1.6',customMarginTop:'12px',border:{width:'2px',style:'dashed'}}},
                  {type:'core/code',attrs:{text:'继承样式',anchor:'plain-code'}},
                  {type:'core/html',attrs:{html:'<pre id="raw-pre">手写预格式化正文</pre>'}},
                  ...['scoped-p','also-scoped','plain-neighbor'].map((anchor,i)=>({type:'core/paragraph',
                    attrs:{anchor,text:'正文<strong>粗体</strong>',...(i===1?{customCss:css}:{})}})),
                  {type:'core/buttons',children:[
                    {type:'core/button',attrs:{text:'样式按钮',url:'/button-detail',textAlign:'center',
                      customTextColor:'#123456',customBackgroundColor:'#abcdef',customGradient:'linear-gradient(90deg,#123456,#abcdef)',
                      customFontSize:'21px',lineHeight:'1.6',customPaddingTop:'12px',customPaddingBottom:'12px',
                      customPaddingLeft:'20px',customPaddingRight:'20px',border:{width:'2px',style:'dashed',color:'#334455'},
                      borderRadius:{all:'7px'}}},
                    {type:'core/button',attrs:{text:'继承按钮',url:'/inherited'}}]},
                  {type:'core/html',attrs:{html:'<a id="raw-button-link" href="/raw">普通链接</a>'}},
                  {type:'core/buttons',attrs:{layout:{type:'flex',orientation:'vertical'}},children:[
                    {type:'core/button',attrs:{text:'垂直按钮',url:'/vertical',buttonWidth:'var:preset|dimension|25'}}]}]}})});
              if(!response.ok) throw Error(await response.text());
              return (await response.json()).id;
            }
            """, rules);
        await page.GotoAsync($"/admin/content/post/{id}?editor=block");
        await OpenBlockPanelsAsync(page);
        try
        {
            foreach (var (index, title) in new[] { (0, "段落"), (1, "标题") })
            {
                await SelectTopLevelBlockAsync(page, index);
                var advanced = await OpenAdvancedAsync(page);
                await advanced.GetByRole(AriaRole.Textbox, new() { Name = "额外 CSS" }).FillAsync("opacity: 0.75;");
                await page.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
                var modal = page.GetByRole(AriaRole.Dialog, new() { NameRegex = new Regex("全局应用.*" + title) });
                await Assertions.Expect(modal.Locator("tbody th")).ToHaveTextAsync(["背景颜色", "文字颜色", "字号", "行高", "外边距"]);
                await Assertions.Expect(modal.Locator("tbody tr td:last-child")).ToHaveTextAsync(["#ffcc00", "#234567", "21px", "1.6", "12px — — —"]);
                if (index == 0)
                {
                    var viewport = page.ViewportSize!;
                    await page.SetViewportSizeAsync(1440, 900);
                    // 等弹窗入场动画结束，再对照 WordPress 静止时的边界。
                    await modal.EvaluateAsync("frame => Promise.all(frame.getAnimations().map(animation => animation.finished))");
                    var desktop = await modal.BoundingBoxAsync();
                    Assert.NotNull(desktop);
                    Assert.InRange(desktop.Width, 959, 961);
                    Assert.InRange(desktop.Height, 497, 500);
                    await CaptureEditorAsync(page, "text-global", "paragraph-review");
                    await page.SetViewportSizeAsync(390, 844);
                    await ReopenCompactBlockSettingsAsync(page);
                    await (await OpenAdvancedAsync(page)).GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
                    await Assertions.Expect(modal.Locator("tbody th")).ToHaveCountAsync(5);
                    await modal.EvaluateAsync("frame => Promise.all(frame.getAnimations().map(animation => animation.finished))");
                    var mobile = await modal.BoundingBoxAsync();
                    Assert.NotNull(mobile);
                    Assert.InRange(mobile.Width, 389, 391);
                    Assert.InRange(mobile.Height, 501, 504);
                    Assert.InRange(mobile.Y + mobile.Height, 843, 845);
                    await CaptureEditorAsync(page, "text-global", "paragraph-review-phone");
                    await page.SetViewportSizeAsync(viewport.Width, viewport.Height);
                    var reviewRows = modal.Locator("tbody tr");
                    await reviewRows.Nth(1).GetByText("文字颜色", new() { Exact = true }).ClickAsync();
                    await Assertions.Expect(reviewRows.Nth(1)).ToHaveAttributeAsync("aria-selected", "false");
                    await page.Keyboard.PressAsync("ArrowDown");
                    await page.Keyboard.PressAsync("Space");
                    await Assertions.Expect(reviewRows.Nth(2)).ToHaveAttributeAsync("aria-selected", "false");
                    await page.Keyboard.PressAsync("Space");
                    await Assertions.Expect(reviewRows.Nth(2)).ToHaveAttributeAsync("aria-selected", "true");
                }
                await modal.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
                await Assertions.Expect(modal).ToHaveCountAsync(0);
            }
            Assert.True(JsonNode.DeepEquals(initial, JsonNode.Parse(await (await page.APIRequest.GetAsync(endpoint)).TextAsync())));
            await Assertions.Expect(page.Locator("#plain-p")).ToHaveCSSAsync("font-size", "21px");
            await Assertions.Expect(page.Locator("#plain-h")).ToHaveCSSAsync("color", "rgb(35, 69, 103)");
            await SaveSiteChangesAsync(page);
            var saved = JsonNode.Parse(await FetchBodyAsync(page, id))!;
            Assert.Equal("#234567", BlockAttrs(saved, 0)["customTextColor"]!.GetValue<string>());
            Assert.Null(BlockAttrs(saved, 1)["customTextColor"]);
            Assert.Equal("opacity: 0.75;", BlockAttrs(saved, 1)["customCss"]!.GetValue<string>());
            var front = await session.Context.NewPageAsync();
            try
            {
                await front.GotoAsync(await PermalinkAsync(page, id));
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("background-color", "rgb(255, 204, 0)");
                await Assertions.Expect(front.Locator("#plain-h")).ToHaveCSSAsync("color", "rgb(35, 69, 103)");
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("margin-top", "12px");
                await Assertions.Expect(front.Locator("#sample-p")).ToHaveCSSAsync("opacity", "0.75");
                await Assertions.Expect(front.Locator("#plain-h")).ToHaveCSSAsync("opacity", "1");
                await Assertions.Expect(front.Locator("#raw-p")).Not.ToHaveCSSAsync("background-color", "rgb(255, 204, 0)");

                // 正文顶层可独立选择文字方向与版式宽度。保存后同类区块仍各自保留宽度。
                await SelectTopLevelBlockAsync(page, 0);
                var toolbar = page.Locator(".npe-wbt");
                async Task ChooseAsync(string label, string option)
                {
                    await toolbar.GetByRole(AriaRole.Button, new() { Name = label, Exact = true }).ClickAsync();
                    await page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^" + option) }).ClickAsync();
                }
                await ChooseAsync("对齐文本", "左对齐文字");
                await Assertions.Expect(page.Locator("#sample-p")).ToHaveClassAsync(new Regex("has-text-align-left"));
                await ChooseAsync("对齐文本", "左对齐文字");
                await Assertions.Expect(page.Locator("#sample-p")).Not.ToHaveClassAsync(new Regex("has-text-align-left"));
                await ChooseAsync("对齐文本", "右对齐文字");
                await ChooseAsync("对齐", "宽幅");
                await Assertions.Expect(page.Locator("#sample-p")).ToHaveClassAsync(new Regex("alignwide"));
                await Assertions.Expect(page.Locator("#sample-p")).ToHaveCSSAsync("text-align", "right");
                await ChooseAsync("对齐", "无");
                await Assertions.Expect(page.Locator("#sample-p")).Not.ToHaveClassAsync(new Regex("alignwide|alignfull"));
                await Assertions.Expect(page.Locator("#sample-p")).ToHaveCSSAsync("text-align", "right");
                await ChooseAsync("对齐", "全幅");
                await SelectTopLevelBlockAsync(page, 1);
                await ChooseAsync("对齐", "宽幅");
                var updated = await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("ControlOrMeta+s"),
                    response => response.Request.Method == "PUT" && new Uri(response.Url).AbsolutePath == $"/api/v1/content/post/{id}");
                Assert.True(updated.Ok);
                var persisted = JsonNode.Parse(await FetchBodyAsync(page, id))!;
                Assert.Equal("right", BlockAttrs(persisted, 0)["align"]!.GetValue<string>());
                Assert.Equal("full", BlockAttrs(persisted, 0)["blockWidth"]!.GetValue<string>());
                Assert.Equal("wide", BlockAttrs(persisted, 1)["blockWidth"]!.GetValue<string>());
                await front.ReloadAsync();
                await Assertions.Expect(front.Locator("#sample-p.alignfull")).ToHaveCSSAsync("text-align", "right");
                await Assertions.Expect(front.Locator("#sample-h.alignwide")).ToBeVisibleAsync();
                await Assertions.Expect(front.Locator("#plain-p")).Not.ToHaveClassAsync(new Regex("alignwide|alignfull"));
                await page.ReloadAsync();
                await Assertions.Expect(page.Locator("#sample-p.alignfull")).ToHaveCSSAsync("text-align", "right");
                await OpenBlockPanelsAsync(page);
                await SelectTopLevelBlockAsync(page, 5);
                await page.GetByRole(AriaRole.Button, new() { Name = "梯度", Exact = true }).ClickAsync();
                var gradientEditor = page.GetByRole(AriaRole.Dialog, new() { Name = "梯度", Exact = true });
                await gradientEditor.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("渐变控制点.*0%") }).First.PressAsync("ArrowRight");
                await Assertions.Expect(gradientEditor.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("渐变控制点.*10%") }).First).ToBeFocusedAsync();
                await page.Keyboard.PressAsync("Escape");
                var borders = page.Locator(".npe-border");
                await borders.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("边框颜色和样式选择器") }).ClickAsync();
                var borderPicker = page.GetByRole(AriaRole.Dialog, new() { Name = "边框颜色和样式" });
                await CaptureEditorAsync(page, "text-border", "palette");
                await borderPicker.GetByRole(AriaRole.Button, new() { Name = "重置", Exact = true }).ClickAsync();
                await Assertions.Expect(borders.GetByRole(AriaRole.Spinbutton, new() { Name = "边框宽度", Exact = true })).ToHaveValueAsync("2");
                await borderPicker.GetByRole(AriaRole.Option).First.ClickAsync();
                await borderPicker.GetByRole(AriaRole.Button, new() { Name = "点线", Exact = true }).ClickAsync();
                await page.Keyboard.PressAsync("Escape");
                await borders.GetByRole(AriaRole.Button, new() { Name = "各边分别调整", Exact = true }).ClickAsync();
                var splitWidths = borders.Locator(".npe-border__edges").GetByRole(AriaRole.Spinbutton);
                await Assertions.Expect(splitWidths).ToHaveCountAsync(4);
                await splitWidths.First.FillAsync("7");
                await Assertions.Expect(page.Locator("#type-p")).ToHaveCSSAsync("border-top-width", "7px");
                await Assertions.Expect(page.Locator("#type-p")).ToHaveCSSAsync("border-right-width", "2px");
                await CaptureEditorAsync(page, "text-border", "separate-edges");
                await borders.GetByRole(AriaRole.Button, new() { Name = "各边统一调整", Exact = true }).ClickAsync();
                await borders.GetByRole(AriaRole.Spinbutton, new() { Name = "边框宽度", Exact = true }).FillAsync("2");
                await borders.GetByRole(AriaRole.Button, new() { Name = "单个圆角" }).ClickAsync();
                await borders.GetByRole(AriaRole.Spinbutton, new() { Name = "右上方", Exact = true }).FillAsync("7");
                await Assertions.Expect(page.Locator("#type-p")).ToHaveCSSAsync("border-top-right-radius", "7px");
                var advanced = await OpenAdvancedAsync(page);
                await advanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
                var review = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 段落 样式" });
                await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync([
                    "梯度", "背景颜色", "文字颜色", "字体", "字号", "字体样式", "字体粗细", "行高",
                    "外边距", "内边距", "Text Align", "文本装饰", "字母实例", "字间距", "边框", "边框半径",
                ]);
                await CaptureEditorAsync(page, "text-global", "border-typography-review");
                await review.GetByRole(AriaRole.Checkbox, new() { Name = "边框半径", Exact = true }).UncheckAsync();
                await review.GetByRole(AriaRole.Checkbox, new() { Name = "字母实例", Exact = true }).UncheckAsync();
                await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
                await Assertions.Expect(page.Locator("#plain-p")).ToHaveCSSAsync("font-style", "italic");
                await page.Keyboard.PressAsync("ControlOrMeta+s");
                var saveChanges = page.Locator(".npe-site-changes");
                await saveChanges.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true }).ClickAsync();
                await Assertions.Expect(saveChanges).ToHaveCountAsync(0);
                await front.ReloadAsync();
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("letter-spacing", "1.2px");
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("padding-left", "5px");
                var publishedGradient = await front.Locator("#plain-p").EvaluateAsync<string>("node => getComputedStyle(node).backgroundImage");
                Assert.Contains("linear-gradient(120deg", publishedGradient, StringComparison.Ordinal);
                Assert.Contains("10%", publishedGradient, StringComparison.Ordinal);
                await Assertions.Expect(front.Locator("#raw-p")).ToHaveCSSAsync("background-image", "none");
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("border-top-style", "dotted");
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("border-top-width", "2px");
                await Assertions.Expect(front.Locator("#type-p")).ToHaveCSSAsync("border-top-right-radius", "7px");
                await Assertions.Expect(front.Locator("#plain-p")).Not.ToHaveCSSAsync("border-top-right-radius", "7px");
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("text-align", "right");
                await Assertions.Expect(front.Locator("#plain-p")).ToHaveCSSAsync("font-weight", "700");
                await Assertions.Expect(front.Locator("#type-p")).ToHaveCSSAsync("text-transform", "uppercase");
                await Assertions.Expect(front.Locator("#plain-p")).Not.ToHaveCSSAsync("text-transform", "uppercase");
                await Assertions.Expect(front.Locator("#raw-p")).Not.ToHaveCSSAsync("letter-spacing", "1.2px");
                // 参考站的代码宽度只有普通和宽幅两档，审阅窗口只列该代码块用到的四项。
                await SelectTopLevelBlockAsync(page, 6);
                await toolbar.GetByRole(AriaRole.Button, new() { Name = "对齐", Exact = true }).ClickAsync();
                await Assertions.Expect(page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^全幅") })).ToHaveCountAsync(0);
                await page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^宽幅") }).ClickAsync();
                await Assertions.Expect(page.Locator("#code-anchor")).ToHaveClassAsync(new Regex("alignwide"));
                var codeAdvanced = await OpenAdvancedAsync(page);
                await codeAdvanced.GetByRole(AriaRole.Textbox, new() { Name = "额外 CSS" }).FillAsync("opacity: .7;");
                await codeAdvanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
                var codeReview = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 代码 样式" });
                await Assertions.Expect(codeReview.Locator("tbody th")).ToHaveTextAsync(["字号", "行高", "外边距", "边框"]);
                await Assertions.Expect(codeReview.Locator("tbody tr td:last-child")).ToHaveTextAsync(["21px", "1.6", "12px — — —", "2px dashed"]);
                await CaptureEditorAsync(page, "code-style", "global-review");
                await codeReview.GetByRole(AriaRole.Checkbox, new() { Name = "行高", Exact = true }).UncheckAsync();
                await codeReview.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
                await SaveSiteChangesAsync(page);
                await front.ReloadAsync();
                await Assertions.Expect(front.Locator("#plain-code")).ToHaveCSSAsync("border-top-width", "2px");
                await Assertions.Expect(front.Locator("#plain-code")).ToHaveCSSAsync("font-size", "21px");
                await Assertions.Expect(front.Locator("#code-anchor")).ToHaveCSSAsync("opacity", "0.7");
                await Assertions.Expect(front.Locator("#raw-pre")).Not.ToHaveCSSAsync("font-size", "21px");
                Assert.Equal("  <tag>\n\n &\t文字", await front.Locator("#code-anchor > code.language-html").TextContentAsync());
                var codeAttrs = BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 6);
                Assert.Equal("1.6", codeAttrs["lineHeight"]!.GetValue<string>());
                Assert.Null(codeAttrs["customFontSize"]);
                await CheckScopedCssAsync(page, front, id, rules);
                await CheckButtonAppearanceAsync(page, front, id);
            }
            finally
            {
                await front.CloseAsync();
            }
        }
        finally
        {
            await RestoreThemeSettingsAsync(page, themeUrl, previous);
        }
    }

    private static async Task CheckButtonAppearanceAsync(IPage page, IPage front, long id)
    {
        // 单个按钮的内容就在画布 span 上，点击文字可从按钮组选中子按钮。
        var button = page.Locator(".npe-button").Filter(new() { HasText = "样式按钮" });
        await button.ClickAsync();
        await Assertions.Expect(button).Not.ToHaveClassAsync(new Regex("is-style-"));
        await page.GetByRole(AriaRole.Radio, new() { Name = "轮廓", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "填充", Exact = true }).ClickAsync();
        await Assertions.Expect(button).ToHaveClassAsync(new Regex("is-style-fill"));
        await page.GetByRole(AriaRole.Radio, new() { Name = "轮廓", Exact = true }).ClickAsync();
        await Assertions.Expect(button).ToHaveClassAsync(new Regex("is-style-outline"));
        await Assertions.Expect(button).ToHaveCSSAsync("border-top-style", "dashed");
        var advanced = await OpenAdvancedAsync(page);
        await advanced.GetByRole(AriaRole.Textbox, new() { Name = "额外 CSS" }).FillAsync("opacity:.7;");
        await advanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
        var review = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 按钮 样式" });
        await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync(["梯度", "背景颜色", "文字颜色", "字号", "行高", "内边距", "边框", "边框半径"]);
        await Assertions.Expect(review.Locator("tbody tr").Nth(5).Locator("td").Last).ToHaveTextAsync("12px 20px");
        await CaptureEditorAsync(page, "button-appearance", "global-review");
        await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await SaveSiteChangesAsync(page);
        var tree = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        var local = tree["blocks"]!.AsArray().First(node => node!["type"]!.GetValue<string>() == "core/buttons")!["children"]![0]!["attrs"]!;
        Assert.Equal("outline", local["style"]!.GetValue<string>());
        Assert.Equal("center", local["textAlign"]!.GetValue<string>());
        Assert.Null(local["customFontSize"]);
        await front.ReloadAsync();
        foreach (var href in new[] { "/button-detail", "/inherited" })
        {
            var link = front.Locator($"a.np-button[href='{href}']");
            await Assertions.Expect(link).ToHaveCSSAsync("font-size", "21px");
            await Assertions.Expect(link).ToHaveCSSAsync("color", "rgb(18, 52, 86)");
            await Assertions.Expect(link).ToHaveCSSAsync("padding", "12px 20px");
            await Assertions.Expect(link).ToHaveCSSAsync("border-top-style", "dashed");
            await Assertions.Expect(link).ToHaveCSSAsync("border-top-left-radius", "7px");
        }
        await Assertions.Expect(front.Locator("a[href='/button-detail']")).ToHaveCSSAsync("opacity", "0.7");
        await Assertions.Expect(front.Locator("#raw-button-link")).Not.ToHaveCSSAsync("border-top-style", "dashed");
        await page.ReloadAsync();
        await Assertions.Expect(button).ToHaveClassAsync(new Regex("is-style-outline"));
        await CheckButtonWidthAsync(page, front, button);
    }

    private static async Task CheckButtonWidthAsync(IPage page, IPage front, ILocator button)
    {
        await button.ClickAsync();
        var panel = page.Locator(".npe-block-tab");
        var slider = panel.GetByRole(AriaRole.Slider, new() { Name = "宽度", Exact = true });
        var control = panel.Locator(".npe-spacing-row:has(input[type=range][aria-label='宽度'])");
        var box = page.Locator(".np-button-box").Filter(new() { HasText = "样式按钮" });
        var link = front.Locator("a[href='/button-detail']");
        await slider.PressAsync("End");
        await UpdateAsync(page);
        await front.ReloadAsync();
        await Assertions.Expect(link.Locator("..")).ToHaveCSSAsync("flex-basis", "100%");
        await slider.PressAsync("Home");
        await Assertions.Expect(box).ToHaveCSSAsync("width", "0px");
        Assert.True((await button.BoundingBoxAsync())!.Width > 0);
        await UpdateAsync(page);
        await front.ReloadAsync();
        Assert.True((await link.BoundingBoxAsync())!.Width > 0);
        await slider.PressAsync("ArrowRight");
        await UpdateAsync(page);
        await front.ReloadAsync();
        foreach (var href in new[] { "/button-detail", "/vertical" })
        {
            var visitorBox = front.Locator($"a[href='{href}']").Locator("..");
            var delta = await visitorBox.EvaluateAsync<double>(
                """
                el => {
                    const group = el.parentElement, probe = document.createElement('span');
                    probe.style.cssText = 'position:absolute;width:var(--np-style-block-gap,.5em);padding:0;border:0';
                    el.append(probe);
                    const gap = probe.getBoundingClientRect().width;
                    probe.remove();
                    const wanted = group.clientWidth * .25 - (group.classList.contains('is-vertical') ? 0 : gap * .75);
                    return el.getBoundingClientRect().width - wanted;
                }
                """);
            Assert.InRange(delta, -1d, 1d);
        }
        await control.GetByRole(AriaRole.Button, new() { Name = "设置自定义值" }).ClickAsync();
        var number = control.GetByRole(AriaRole.Spinbutton, new() { Name = "宽度", Exact = true });
        await Assertions.Expect(number).ToHaveValueAsync("25");
        await control.Locator("select").SelectOptionAsync("px");
        await number.FillAsync("180");
        await Assertions.Expect(box).ToHaveCSSAsync("width", "180px");
        await CaptureEditorAsync(page, "button-width", "custom-pixels");
        var advanced = await OpenAdvancedAsync(page);
        await advanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
        var review = page.GetByRole(AriaRole.Dialog, new() { Name = "全局应用 按钮 样式" });
        await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync(["Width"]);
        await Assertions.Expect(review.Locator("tbody tr td:last-child")).ToHaveTextAsync("180px");
        await CaptureEditorAsync(page, "button-width", "global-review");
        await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await SaveSiteChangesAsync(page);
        await front.ReloadAsync();
        await Assertions.Expect(front.Locator("a[href='/inherited']").Locator("..")).ToHaveCSSAsync("width", "180px");
        await Assertions.Expect(front.Locator("a[href='/vertical']").Locator("..")).Not.ToHaveCSSAsync("width", "180px");
        await page.ReloadAsync();
        await Assertions.Expect(box).ToHaveCSSAsync("width", "180px");
    }

    private static async Task CheckFiguresAsync(AdminSession session)
    {
        // 同站另建图表草稿：真实媒体与旧 url、未知属性仅用 REST 备料，修改仍走作者内联源码。
        var page = session.Page;
        var source = page.Locator("textarea.npe-block-html__source");
        var uploaded = await UploadEditorImageAsync(page, "html-roundtrip");
        var id = await page.EvaluateAsync<long>(
            """
            async (media) => {
              const ctx = JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const headers = { [ctx.csrf.header]: ctx.csrf.token };
              const created = await fetch(ctx.apiBase + '/content/post', {
                method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' },
                body: JSON.stringify({ title: '图片表格 HTML 往返', status: 'draft', body: { v: 1, blocks: [
                  { id: 'html-image', type: 'core/image', name: '保留图片名称', attrs: {
                    url: media.url, media: media.id, width: 64, height: 48, size: 'large',
                    alt: '原替代文字', caption: '原图注', pluginHint: { keep: true }
                  } },
                  { id: 'html-table', type: 'core/table', name: '保留表格名称', attrs: {
                    rows: [{ cells: ['名称', '值'] }, { cells: ['原甲', '原乙'] }],
                    hasHeader: true, caption: '原表注', pluginHint: { keep: true }
                  } }
                ] } })
              });
              if (!created.ok) throw new Error('创建图表场景草稿失败 ' + await created.text());
              return (await created.json()).id;
            }
            """, new { id = uploaded.GetProperty("id").GetInt64(), url = uploaded.GetProperty("url").GetString() });
        await page.GotoAsync($"/admin/content/post/{id}?editor=block");
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        var baseline = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        var expected = baseline.DeepClone();
        var imageUrl = BlockAttrs(baseline, 0)["url"]!.GetValue<string>();
        await OpenBlockPanelsAsync(page);
        await OpenRowHtmlAsync(page, 0);
        await Assertions.Expect(source).ToHaveValueAsync(new Regex("^<figure><img "));
        var imageSource = $"<figure><a href=\"https://example.com/image\"><img src=\"{imageUrl}\" alt=\"图 &amp; 文字\" width=\"96\" height=\"72\"></a><figcaption><em>图</em> &amp; 说明</figcaption></figure>";
        var invalidImage = imageSource.Replace("https://example.com/image", "javascript:alert(1)", StringComparison.Ordinal);
        await ApplyHtmlAsync(page, invalidImage);
        await ExpectVisibleAsync(page.Locator(".npe-block-html__feedback [role=alert]"));
        await Assertions.Expect(source).ToHaveValueAsync(invalidImage);
        await Assertions.Expect(page.Locator(".npe-image figcaption")).ToHaveTextAsync("原图注");
        Assert.True(JsonNode.DeepEquals(baseline, JsonNode.Parse(await FetchBodyAsync(page, id))));
        await ApplyHtmlAsync(page, imageSource);
        await Assertions.Expect(source).ToHaveCountAsync(0);
        var imageAttrs = BlockAttrs(expected, 0);
        imageAttrs["alt"] = "图 & 文字";
        imageAttrs["width"] = 96;
        imageAttrs["height"] = 72;
        imageAttrs["link"] = "https://example.com/image";
        imageAttrs["caption"] = "<em>图</em> &amp; 说明";

        // 表格经画布工具栏打开；不规则网格不得应用，修正后保留表头、合并及逐格对齐。
        await page.Locator("table.npe-table td").First.ClickAsync();
        await page.Locator("table.npe-table").HoverAsync();
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "作为 HTML 编辑", Exact = true }).ClickAsync();
        await Assertions.Expect(source).ToHaveValueAsync(new Regex("^<figure><table>"));
        const string invalidTable = "<figure><table><tbody><tr><td>甲</td><td>乙</td></tr><tr><td>缺列</td></tr></tbody></table></figure>";
        await ApplyHtmlAsync(page, invalidTable);
        await ExpectVisibleAsync(page.Locator(".npe-block-html__feedback [role=alert]"));
        await Assertions.Expect(source).ToHaveValueAsync(invalidTable);
        await Assertions.Expect(page.Locator("table.npe-table tr")).ToHaveCountAsync(2);
        Assert.True(JsonNode.DeepEquals(baseline, JsonNode.Parse(await FetchBodyAsync(page, id))));
        const string tableSource = "<figure><table><thead><tr><th>名称</th><th class=\"has-text-align-right\" data-align=\"right\">值</th></tr></thead><tbody><tr><td colspan=\"2\">合并 &amp; 文字</td></tr><tr><td rowspan=\"2\">跨行</td><td data-align=\"right\">甲</td></tr><tr><td class=\"has-text-align-right\" data-align=\"right\">乙</td></tr></tbody></table><figcaption><strong>表</strong> &amp; 说明</figcaption></figure>";
        await ApplyHtmlAsync(page, tableSource);
        await Assertions.Expect(source).ToHaveCountAsync(0);
        BlockAttrs(expected, 1)["rows"] = JsonNode.Parse("""
            [{"cells":["名称","值"],"alignments":[null,"right"]},
             {"cells":["合并 &amp; 文字"],"spans":[{"colspan":2}]},
             {"cells":["跨行","甲"],"alignments":[null,"right"],"spans":[{"rowspan":2},null]},
             {"cells":["乙"],"alignments":["right"]}]
            """);
        BlockAttrs(expected, 1)["caption"] = "<strong>表</strong> &amp; 说明";
        await SaveBodyAndAssertAsync(page, id, expected);
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npe-doc > *")).ToHaveCountAsync(2);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));
        await OpenBlockPanelsAsync(page);
        foreach (var index in new[] { 0, 1 })
        {
            await OpenRowHtmlAsync(page, index);
            // 对属性按 DOM 语义核对，序列化顺序不影响验收。
            Assert.True(await source.EvaluateAsync<bool>("""
                (element, index) => {
                  const figure = new DOMParser().parseFromString(element.value, 'text/html').body.firstElementChild;
                  return figure.tagName === 'FIGURE' && !figure.attributes.length && (index === 0
                    ? figure.querySelector('a').getAttribute('href') === 'https://example.com/image'
                      && figure.querySelector('img').getAttribute('width') === '96'
                      && figure.querySelector('img').getAttribute('alt') === '图 & 文字'
                    : figure.querySelectorAll('thead th').length === 2
                      && figure.querySelector('[colspan="2"]')?.textContent === '合并 & 文字'
                      && figure.querySelector('[rowspan="2"]')?.textContent === '跨行');
                }
                """, index));
            await ReturnVisualAsync(page);
        }
        var preview = await session.Context.NewPageAsync();
        await preview.GotoAsync($"/_np/preview/{id}");
        var previewImage = preview.Locator("figure img[alt='图 & 文字']");
        await ExpectVisibleAsync(previewImage);
        await Assertions.Expect(previewImage).ToHaveAttributeAsync("src", imageUrl);
        await Assertions.Expect(previewImage).ToHaveAttributeAsync("width", "96");
        await Assertions.Expect(previewImage).ToHaveAttributeAsync("height", "72");
        await Assertions.Expect(preview.Locator("figure a:has(img)")).ToHaveAttributeAsync("href", "https://example.com/image");
        await preview.WaitForFunctionAsync("() => [...document.querySelectorAll('figure img')].some(img => img.alt === '图 & 文字' && img.complete && img.naturalWidth > 0)");
        await Assertions.Expect(preview.Locator("table.np-table thead th")).ToHaveCountAsync(2);
        await Assertions.Expect(preview.Locator("table.np-table [colspan='2']")).ToHaveTextAsync("合并 & 文字");
        await Assertions.Expect(preview.Locator("table.np-table [rowspan='2']")).ToHaveTextAsync("跨行");
        await Assertions.Expect(preview.Locator("table.np-table tr").Last.Locator("td")).ToHaveCSSAsync("text-align", "right");
        await Assertions.Expect(preview.Locator("figure.np-image figcaption")).ToHaveTextAsync("图 & 说明");
        // 表注与 table 同属 figure，不能把图片说明或别处的 figcaption 当成表注。
        var tableFigure = preview.Locator("table.np-table").Locator("xpath=parent::figure");
        await Assertions.Expect(tableFigure).ToHaveClassAsync(new Regex("\\bnp-block-table\\b"));
        await Assertions.Expect(tableFigure.Locator(":scope > table.np-table")).ToHaveCountAsync(1);
        await Assertions.Expect(tableFigure.Locator(":scope > table + figcaption")).ToHaveTextAsync("表 & 说明");
        await CaptureEditorAsync(preview, "block-html", "figure-preview");
        await preview.CloseAsync();
    }

    /// <summary>同站通过真实插入器创建按钮、直链视频和嵌入，源码两种出口均贯通预览与发布。</summary>
    private static async Task CheckButtonVideoEmbedAsync(AdminSession session)
    {
        var page = await OpenEditorAsync(session);
        await page.SetViewportSizeAsync(1440, 1100);
        await FillTitleAsync(page, "按钮视频嵌入内联 HTML");
        await page.Keyboard.PressAsync("Enter");
        await InsertHtmlBlockAsync(page, "多个按钮");
        await page.Keyboard.TypeAsync("原按钮");
        await Assertions.Expect(page.Locator(".npe-buttons .npe-button")).ToHaveTextAsync("原按钮");
        await page.Keyboard.PressAsync("Escape");
        await page.Locator(".npe-breadcrumb__button", new PageLocatorOptions { HasText = "多个按钮" }).ClickAsync();
        await InsertHtmlBlockAsync(page, "视频");
        await OpenBlockPanelsAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "从 URL 插入", Exact = true }).ClickAsync();
        var videoAddress = page.GetByRole(AriaRole.Dialog, new() { Name = "从 URL 插入", Exact = true }).GetByRole(AriaRole.Textbox);
        await videoAddress.FillAsync("/media/reference.mp4");
        await videoAddress.PressAsync("Enter");
        var video = page.Locator("figure.npe-video");
        await video.Locator("figcaption").ClickAsync();
        await page.Keyboard.TypeAsync("原视频说明");
        await video.Locator(".npe-video__body").ClickAsync();
        await InsertHtmlBlockAsync(page, "嵌入");
        var embed = page.Locator("figure.npe-embed");
        await embed.Locator("input[type=url]").FillAsync("https://www.bilibili.com/video/BV1xx411c7mD");
        await embed.Locator("input[type=url]").PressAsync("Enter");
        await Assertions.Expect(embed).ToHaveAttributeAsync("data-state", "ready");
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var baseline = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        var expected = baseline.DeepClone();
        Assert.Equal("core/buttons", baseline["blocks"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("core/video", baseline["blocks"]![1]!["type"]!.GetValue<string>());
        Assert.Equal("core/embed", baseline["blocks"]![2]!["type"]!.GetValue<string>());
        // 类型先由基线确认，后续按身份更新同一节点，整树比较仍覆盖所有邻块。
        var buttonsBlock = Assert.Single(expected["blocks"]!.AsArray(), node => node!["type"]!.GetValue<string>() == "core/buttons")!;
        var buttonBlock = Assert.Single(buttonsBlock["children"]!.AsArray(), node => node!["type"]!.GetValue<string>() == "core/button")!;
        Assert.Equal("原按钮", buttonBlock["attrs"]!["text"]!.GetValue<string>());
        var videoBlock = Assert.Single(expected["blocks"]!.AsArray(), node => node!["type"]!.GetValue<string>() == "core/video")!;
        var embedBlock = Assert.Single(expected["blocks"]!.AsArray(), node => node!["type"]!.GetValue<string>() == "core/embed")!;

        // 子按钮使用真实列表菜单，父「多个按钮」保留，直接按钮出口返回视觉。
        await OpenBlockPanelsAsync(page);
        var parentRow = TopLevelBlockRow(page, 0);
        if (await parentRow.GetAttributeAsync("aria-expanded") == "false")
            await parentRow.Locator(".npe-lv__expander").ClickAsync();
        await page.Locator(".npe-lv tr[aria-level='2']").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "作为 HTML 编辑", Exact = true }).ClickAsync();
        var source = page.Locator("textarea.npe-block-html__source");
        await Assertions.Expect(source).ToBeFocusedAsync();
        await Assertions.Expect(source).ToHaveValueAsync(new Regex("^<div class=\"wp-block-button\"><a "));
        const string buttonSource = "<div class=\"wp-block-button\"><a class=\"wp-block-button__link wp-element-button\" href=\"/detail\" target=\"_blank\" rel=\"noopener\">修改<strong>按钮</strong></a></div>";
        await ApplyHtmlAsync(page, buttonSource);
        await Assertions.Expect(page.Locator(".npe-buttons .npe-button strong")).ToHaveTextAsync("按钮");
        var buttonAttrs = buttonBlock["attrs"]!.AsObject();
        buttonAttrs["text"] = "修改<strong>按钮</strong>";
        buttonAttrs["url"] = "/detail";
        buttonAttrs["target"] = "_blank";
        buttonAttrs["rel"] = "noopener";

        var button = page.Locator(".npe-buttons .npe-button");
        await button.ClickAsync();
        var buttonLink = page.GetByRole(AriaRole.Dialog, new() { Name = "按钮链接", Exact = true });
        await Assertions.Expect(buttonLink).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("ControlOrMeta+k");
        await buttonLink.GetByRole(AriaRole.Button, new() { Name = "编辑", Exact = true }).ClickAsync();
        await buttonLink.GetByRole(AriaRole.Combobox).FillAsync("/updated-button");
        await buttonLink.GetByRole(AriaRole.Combobox).PressAsync("Enter");
        await Assertions.Expect(buttonLink.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", "/updated-button");
        await Assertions.Expect(buttonLink.GetByRole(AriaRole.Link)).ToBeFocusedAsync();
        await Assertions.Expect(buttonLink.GetByRole(AriaRole.Combobox)).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(button.Locator("a")).ToHaveCountAsync(0);
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "移除链接", Exact = true }).ClickAsync();
        await UndoEditorAsync(page);
        await button.ClickAsync();
        await Assertions.Expect(buttonLink.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", "/updated-button");
        await page.Keyboard.PressAsync("Escape");
        buttonAttrs["url"] = "/updated-button";
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "对齐文本", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new() { Name = "右对齐文字", Exact = true }).ClickAsync();
        await Assertions.Expect(button).ToHaveClassAsync(new Regex("has-text-align-right"));
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "作为 HTML 编辑", Exact = true }).ClickAsync();
        var aligned = await source.InputValueAsync();
        Assert.Contains("has-text-align-right", aligned, StringComparison.Ordinal);
        await ApplyHtmlAsync(page, aligned.Replace("has-text-align-right", "has-text-align-center", StringComparison.Ordinal));
        buttonAttrs["textAlign"] = "center";

        var bar = page.Locator(".npe-wbt");
        await bar.GetByRole(AriaRole.Button, new() { Name = "对齐", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new() { Name = "全幅", Exact = true }).ClickAsync();
        await bar.GetByRole(AriaRole.Button, new() { Name = "更改项目对齐", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "项目间距", Exact = true }).ClickAsync();
        await bar.GetByRole(AriaRole.Button, new() { Name = "修改垂直对齐", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new() { Name = "底部对齐", Exact = true }).ClickAsync();
        if (buttonsBlock["attrs"] is not JsonObject groupAttrs)
            buttonsBlock["attrs"] = groupAttrs = new JsonObject();
        groupAttrs["align"] = "full";
        groupAttrs["layout"] = new JsonObject { ["type"] = "flex", ["justifyContent"] = "space-between", ["verticalAlignment"] = "bottom" };
        await Assertions.Expect(page.Locator(".npe-buttons")).ToHaveCSSAsync("justify-content", "space-between");

        // 视频布尔属性和真实富文本说明均可写；这次用「选项 → 可视化编辑」出口。
        await OpenRowHtmlAsync(page, 1);
        await Assertions.Expect(source).ToHaveValueAsync(new Regex("^<figure class=\"wp-block-video\">"));
        const string videoSource = "<figure class=\"wp-block-video\"><video controls loop muted src=\"/media/changed.mp4\"></video><figcaption class=\"wp-element-caption\"><strong>视频</strong><br>说明</figcaption></figure>";
        await source.FillAsync(videoSource);
        await CaptureEditorAsync(page, "wp-block-controls", "desktop-video-source");
        await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "可视化编辑", Exact = true }).ClickAsync();
        await Assertions.Expect(source).ToHaveCountAsync(0);
        await Assertions.Expect(video.Locator("video")).ToHaveAttributeAsync("src", "/media/changed.mp4");
        await Assertions.Expect(video.Locator("figcaption strong")).ToHaveTextAsync("视频");
        await Assertions.Expect(video.Locator("figcaption br")).ToHaveCountAsync(1);
        var videoAttrs = videoBlock["attrs"]!.AsObject();
        videoAttrs["src"] = "/media/changed.mp4";
        videoAttrs["loop"] = true;
        videoAttrs["muted"] = true;
        videoAttrs["playsInline"] = false;
        videoAttrs["caption"] = "<strong>视频</strong><br>说明";

        // 真实 WebVTT 上传后编辑语言、用途和默认状态，保存整棵树并由前台静态文件端点取回。
        await video.Locator(".npe-video__body").ClickAsync();
        var toolbar = page.Locator(".npe-wbt");
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "对齐", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new() { NameRegex = new Regex("^宽幅") }).ClickAsync();
        await Assertions.Expect(video).ToHaveClassAsync(new Regex("alignwide"));
        videoAttrs["align"] = "wide";
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "替换", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "/media/changed.mp4" })).ToBeVisibleAsync();
        await CaptureEditorAsync(page, "wp-block-controls", "desktop-video-replace");
        await page.Keyboard.PressAsync("Escape");
        var trackButton = toolbar.GetByRole(AriaRole.Button, new() { Name = "文字音轨", Exact = true });
        await trackButton.ClickAsync();
        await page.Locator("input[type=file][accept*=vtt]").SetInputFilesAsync(new FilePayload
        {
            Name = "captions.vtt",
            MimeType = "text/vtt",
            Buffer = System.Text.Encoding.UTF8.GetBytes("WEBVTT\n\n00:00:00.000 --> 00:00:02.000\n中文字幕\n"),
        });
        var editTrack = page.GetByRole(AriaRole.Dialog, new() { Name = "编辑音轨", Exact = true });
        await editTrack.GetByLabel("标签", new() { Exact = true }).FillAsync("中文字幕");
        await editTrack.GetByLabel("源语言", new() { Exact = true }).FillAsync("zh");
        await editTrack.GetByLabel("属性", new() { Exact = true }).SelectOptionAsync("captions");
        await editTrack.GetByLabel("设为默认轨道", new() { Exact = true }).CheckAsync();
        await CaptureEditorAsync(page, "wp-block-controls", "desktop-video-track");
        await editTrack.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "编辑 中文字幕" })).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await OpenRowHtmlAsync(page, 1);
        await Assertions.Expect(source).ToHaveValueAsync(new Regex("<track [^>]*srclang=\"zh\"[^>]*default"));
        await ReturnVisualAsync(page);
        await SaveDraftAsync(page);
        var savedVideo = Assert.Single(JsonNode.Parse(await FetchBodyAsync(page, id))!["blocks"]!.AsArray(),
            node => JsonNode.DeepEquals(node!["id"], videoBlock["id"]))!;
        Assert.Equal("core/video", savedVideo["type"]!.GetValue<string>());
        var tracks = savedVideo["attrs"]!["tracks"]!;
        var track = Assert.Single(tracks.AsArray())!;
        Assert.Equal("captions", track["kind"]!.GetValue<string>());
        Assert.True(track["default"]!.GetValue<bool>());
        Assert.True(track["id"]!.GetValue<long>() > 0);
        videoAttrs["tracks"] = tracks.DeepClone();

        // 嵌入只允许 URL 文本；修正后点邻块保持源码打开，正常保存会重新解析提供者。
        await OpenRowHtmlAsync(page, 2);
        const string embedSource = "<figure class=\"wp-block-embed\"><div class=\"wp-block-embed__wrapper\">\nhttps://vimeo.com/123456\n</div></figure>";
        await ApplyHtmlAsync(page, embedSource.Replace("https://vimeo.com/123456", "<iframe src=\"https://example.com/\"></iframe>", StringComparison.Ordinal));
        await Assertions.Expect(page.Locator(".npe-block-html__feedback [role=alert]")).ToBeVisibleAsync();
        await source.FillAsync(embedSource);
        await video.Locator(".npe-video__body").ClickAsync();
        await Assertions.Expect(source).ToHaveValueAsync(embedSource);
        var embedAttrs = embedBlock["attrs"]!.AsObject();
        embedAttrs["url"] = "https://vimeo.com/123456";
        embedAttrs.Remove("provider");
        await SaveBodyAndAssertAsync(page, id, expected);
        await source.FocusAsync();
        await ReturnVisualAsync(page);
        await Assertions.Expect(embed).ToHaveAttributeAsync("data-provider", "vimeo");
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npe-doc > *")).ToHaveCountAsync(3);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await FetchBodyAsync(page, id))));

        var front = await session.Context.NewPageAsync();
        // 嵌入断言检查本站生成的地址与样式，播放器响应用本地夹具。
        await front.RouteAsync("https://player.vimeo.com/**", static route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = "<!doctype html><title>Vimeo fixture</title>",
        }));
        await front.GotoAsync($"/_np/preview/{id}");
        await AssertHtmlMediaFrontAsync(front);
        await PublishAsync(page);
        await front.GotoAsync(await PermalinkAsync(page, id));
        await AssertHtmlMediaFrontAsync(front);
        await CaptureEditorAsync(front, "wp-block-controls", "published-button-video-embed");
        await CheckButtonGapAsync(page, front, id);
        await front.CloseAsync();
    }

    private static async Task CheckButtonGapAsync(IPage page, IPage front, long id)
    {
        await page.ReloadAsync();
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 0);
        var inspector = page.Locator(".npe-block-tab");
        var styles = inspector.GetByRole(AriaRole.Tab, new() { Name = "样式", Exact = true });
        if (await styles.CountAsync() > 0)
            await styles.ClickAsync();
        var vertical = inspector.GetByRole(AriaRole.Slider, new() { NameRegex = new Regex("^垂直.*区块间") });
        var horizontal = inspector.GetByRole(AriaRole.Slider, new() { NameRegex = new Regex("^水平.*区块间") });
        await vertical.PressAsync("End");
        await horizontal.PressAsync("Home");
        await horizontal.PressAsync("ArrowRight");
        await Assertions.Expect(horizontal).ToHaveAttributeAsync("aria-valuetext", "最小");
        var group = page.Locator(".npe-doc .np-buttons");
        await AssertButtonGapsAsync(group);
        await UpdateAsync(page);
        var saved = BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 0)["buttonGap"]!.AsObject();
        Assert.Equal("var:preset|spacing|80", saved["top"]!.GetValue<string>());
        Assert.Equal("var:preset|spacing|10", saved["left"]!.GetValue<string>());
        await front.ReloadAsync();
        var published = front.Locator(".np-buttons");
        await AssertButtonGapsAsync(published);
        await page.ReloadAsync();
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 0);
        await AssertButtonGapsAsync(group);
        var advanced = await OpenAdvancedAsync(page);
        await advanced.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true }).ClickAsync();
        var review = page.GetByRole(AriaRole.Dialog, new() { NameRegex = new Regex("全局应用.*按钮") });
        await Assertions.Expect(review.Locator("tbody th")).ToHaveTextAsync(["区块间距"]);
        var baseline = JsonNode.Parse(await (await page.APIRequest.GetAsync("/api/v1/admin/themes/active/block-styles")).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{baseline["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        try
        {
            await review.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
            await SaveSiteChangesAsync(page);
            Assert.Null(BlockAttrs(JsonNode.Parse(await FetchBodyAsync(page, id))!, 0)["buttonGap"]);
            await front.ReloadAsync();
            await AssertButtonGapsAsync(published);
        }
        finally
        {
            await RestoreThemeSettingsAsync(page, themeUrl, previous);
        }
    }

    /// <summary>在当前画布或前台解析主题间距预设，分别校验行距和列距。</summary>
    private static async Task AssertButtonGapsAsync(ILocator group)
    {
        // 响应式预设按画布或页面的宽度计算，两个界面可以得到不同像素值。
        var expected = await group.EvaluateAsync<string[]>("""
            element => {
              const probe = document.createElement('div');
              probe.style.cssText = 'position:absolute;visibility:hidden;display:grid;gap:var(--np-spacing-80) var(--np-spacing-10)';
              (element.closest('.npe-canvas') ?? element.parentElement).append(probe);
              try {
                const css = getComputedStyle(probe);
                return [css.rowGap, css.columnGap];
              } finally {
                probe.remove();
              }
            }
            """);
        Assert.NotEqual(expected[0], expected[1]);
        await Assertions.Expect(group).ToHaveCSSAsync("row-gap", expected[0]);
        await Assertions.Expect(group).ToHaveCSSAsync("column-gap", expected[1]);
    }

    private static async Task AssertHtmlMediaFrontAsync(IPage page)
    {
        await Assertions.Expect(page.Locator(".np-buttons a.np-button")).ToHaveAttributeAsync("href", "/updated-button");
        await Assertions.Expect(page.Locator(".np-buttons a.np-button")).ToHaveAttributeAsync("target", "_blank");
        await Assertions.Expect(page.Locator(".np-buttons")).ToHaveCSSAsync("justify-content", "space-between");
        await Assertions.Expect(page.Locator(".np-buttons")).ToHaveCSSAsync("align-items", "flex-end");
        await Assertions.Expect(page.Locator(".np-buttons")).ToHaveClassAsync(new Regex("alignfull"));
        await Assertions.Expect(page.Locator(".np-buttons a.np-button")).ToHaveCSSAsync("text-align", "center");
        await Assertions.Expect(page.Locator(".np-buttons a.np-button strong")).ToHaveTextAsync("按钮");
        await Assertions.Expect(page.Locator("figure.np-video video")).ToHaveAttributeAsync("src", "/media/changed.mp4");
        await Assertions.Expect(page.Locator("figure.np-video video")).ToHaveAttributeAsync("loop", "");
        await Assertions.Expect(page.Locator("figure.np-video video")).ToHaveAttributeAsync("muted", "");
        await Assertions.Expect(page.Locator("figure.np-video figcaption strong")).ToHaveTextAsync("视频");
        await Assertions.Expect(page.Locator("figure.np-video figcaption br")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("figure.np-video")).ToHaveClassAsync(new Regex("alignwide"));
        var captions = page.Locator("figure.np-video track[default][srclang=zh][kind=captions]");
        await Assertions.Expect(captions).ToHaveAttributeAsync("label", "中文字幕");
        var file = await page.APIRequest.GetAsync((await captions.GetAttributeAsync("src"))!);
        Assert.True(file.Ok);
        Assert.StartsWith("text/vtt", file.Headers["content-type"], StringComparison.Ordinal);
        Assert.Equal("nosniff", file.Headers["x-content-type-options"]);
        Assert.Contains("中文字幕", await file.TextAsync(), StringComparison.Ordinal);
        await Assertions.Expect(page.Locator("figure.np-embed iframe")).ToHaveAttributeAsync("src", new Regex("player\\.vimeo\\.com"));
    }

    private static async Task<long> CheckSeparatorClassicAsync(AdminSession session)
    {
        var page = await OpenEditorAsync(session);
        var uploaded = await UploadEditorImageAsync(page, "classic-dialog-image", alt: "经典附件");
        var imageId = uploaded.GetProperty("id").GetInt64();
        await FillTitleAsync(page, "分隔符与经典区块");
        await page.Keyboard.PressAsync("Enter");
        await InsertHtmlBlockAsync(page, "分隔符");
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 0);
        await page.Locator("label.npe-style").Filter(new() { HasText = "宽线" }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > hr")).ToHaveClassAsync(new Regex("is-style-wide"));
        await page.GetByRole(AriaRole.Button, new() { Name = "样式 选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
        await OpenRowHtmlAsync(page, 0);
        var source = page.Locator("textarea.npe-block-html__source");
        await Assertions.Expect(source).ToHaveValueAsync("""<hr class="wp-block-separator has-alpha-channel-opacity"/>""");
        const string decorative = """<div class="wp-block-separator has-alpha-channel-opacity is-style-dots" id="chapter"></div>""";
        await ApplyHtmlAsync(page, decorative.Replace("id=", "onclick=\"bad()\" id=", StringComparison.Ordinal));
        await Assertions.Expect(page.Locator(".npe-block-html__feedback [role=alert]")).ToBeVisibleAsync();
        await ApplyHtmlAsync(page, decorative);
        await Assertions.Expect(page.Locator(".npe-doc > div#chapter.is-style-dots")).ToBeVisibleAsync();
        await SelectTopLevelBlockAsync(page, 0);
        var gradientRow = page.GetByRole(AriaRole.Button, new() { Name = "梯度", Exact = true });
        await gradientRow.ClickAsync();
        var gradient = page.GetByRole(AriaRole.Dialog, new() { Name = "梯度", Exact = true });
        var stop = gradient.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("渐变控制点.*0%") }).First;
        await stop.PressAsync("ArrowRight");
        var firstStop = gradient.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("渐变控制点.*10%") }).First;
        await Assertions.Expect(firstStop).ToBeFocusedAsync();
        await firstStop.ClickAsync();
        var pickerDialog = page.GetByRole(AriaRole.Dialog, new() { Name = "自定义颜色选择器", Exact = true });
        await Assertions.Expect(pickerDialog).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(pickerDialog).ToHaveCountAsync(0);
        await gradient.GetByRole(AriaRole.Combobox).SelectOptionAsync("radial");
        await Assertions.Expect(gradient.GetByRole(AriaRole.Spinbutton)).ToHaveCountAsync(0);
        await CaptureEditorAsync(page, "separator-gradient", "radial");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(gradientRow).ToBeFocusedAsync();
        await OpenRowHtmlAsync(page, 0);
        await Assertions.Expect(source).ToHaveValueAsync(decorative.Replace("is-style-dots", "has-background is-style-dots", StringComparison.Ordinal));
        await ReturnVisualAsync(page);
        await InsertHtmlBlockAsync(page, "经典");
        await OpenBlockPanelsAsync(page);
        await OpenRowHtmlAsync(page, 1);
        const string classic = "<p>第一段</p><h2>原标题</h2><table><tbody><tr><td>表格</td></tr></tbody></table><custom-tag>未知内容</custom-tag>";
        await ApplyHtmlAsync(page, classic);
        var toolbar = page.Locator(".npe-wbt");
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "经典编辑器", Exact = true });
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "编辑", Exact = true }).ClickAsync();
        var rich = dialog.Locator(".npc-content[contenteditable=true]");
        await rich.Locator("p").First.ClickAsync();
        await MoveEditorCaretAsync(page, "End");
        await page.Keyboard.TypeAsync("丢弃");
        var mediaButton = dialog.Locator("button[data-cmd=media]");
        await mediaButton.ClickAsync();
        var picker = page.Locator("dialog.np-picker[open]");
        await Assertions.Expect(picker).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(picker).ToHaveCountAsync(0);
        await Assertions.Expect(rich).ToContainTextAsync("丢弃");
        await mediaButton.ClickAsync();
        var imageChoice = picker.Locator($"button[data-np-picker-id='{imageId}']");
        await imageChoice.ClickAsync();
        await picker.GetByRole(AriaRole.Button, new() { Name = "插入至文章", Exact = true }).ClickAsync();
        await Assertions.Expect(rich.Locator("img[alt=经典附件]")).ToHaveAttributeAsync("src", new Regex("/media/"));
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "编辑", Exact = true }).ClickAsync();
        await Assertions.Expect(rich.Locator("p").First).ToHaveTextAsync("第一段");
        await rich.Locator("p").First.ClickAsync();
        await MoveEditorCaretAsync(page, "End");
        await page.Keyboard.TypeAsync("已编辑");
        await CaptureEditorAsync(page, "separator-classic", "classic-dialog");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true }).ClickAsync();
        await SaveDraftAsync(page);
        var id = ContentIdOf(page.Url);
        var before = JsonNode.Parse(await FetchBodyAsync(page, id))!;
        var savedGradient = before["blocks"]![0]!["attrs"]!["customGradient"]!.GetValue<string>();
        Assert.Equal("radial-gradient(rgb(6,147,227) 10%,rgb(155,81,224) 100%)", savedGradient);
        var original = before["blocks"]![1]!;
        Assert.Equal("core/freeform", original["type"]!.GetValue<string>());
        Assert.Contains("<custom-tag>未知内容</custom-tag>", original["attrs"]!["html"]!.GetValue<string>(), StringComparison.Ordinal);
        await OpenRowHtmlAsync(page, 1);
        await Assertions.Expect(source).ToHaveValueAsync(new Regex("第一段已编辑"));
        await ReturnVisualAsync(page);
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "转换为区块", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("原标题");
        await UndoEditorAsync(page);
        await Assertions.Expect(page.Locator(".npe-doc > .npe-classic")).ToHaveCountAsync(1);
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "重做", Exact = true }).ClickAsync();
        await SaveDraftAsync(page);
        var after = JsonNode.Parse(await FetchBodyAsync(page, id))!["blocks"]!.AsArray();
        Assert.Equal(new[] { "core/separator", "core/paragraph", "core/heading", "core/table", "core/html" },
            after.Select(block => block!["type"]!.GetValue<string>()).ToArray());
        Assert.True(JsonNode.DeepEquals(before["blocks"]![0], after[0]));
        Assert.True(JsonNode.DeepEquals(original["id"], after[1]!["id"]));
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("原标题");
        await page.Locator(".npe-doc > #chapter").ClickAsync();
        await OpenBlockPanelsAsync(page);
        await gradientRow.ClickAsync();
        await Assertions.Expect(gradient.GetByRole(AriaRole.Combobox)).ToHaveValueAsync("radial");
        await Assertions.Expect(firstStop).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        var viewport = page.ViewportSize!;
        await page.SetViewportSizeAsync(390, 844);
        await ReopenCompactBlockSettingsAsync(page);
        await gradientRow.ClickAsync();
        var phoneBox = await gradient.BoundingBoxAsync();
        Assert.NotNull(phoneBox);
        Assert.InRange(phoneBox.X, 0, 390 - phoneBox.Width + 1);
        Assert.InRange(phoneBox.Y, 0, 844 - phoneBox.Height + 1);
        await CaptureEditorAsync(page, "separator-gradient", "phone");
        await page.Keyboard.PressAsync("Escape");
        await page.SetViewportSizeAsync(viewport.Width, viewport.Height);
        await PublishAsync(page);
        var front = await session.Context.NewPageAsync();
        await front.GotoAsync(await PermalinkAsync(page, id));
        await Assertions.Expect(front.Locator("div#chapter.is-style-dots.has-background")).ToHaveCSSAsync("background-image", "none");
        await Assertions.Expect(front.GetByText("第一段已编辑", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(front.Locator("table td").Filter(new() { HasText = "表格" })).ToHaveCountAsync(1);
        await CaptureEditorAsync(front, "separator-classic", "published");
        await CheckSeparatorGlobalStylesAsync(page, front, id);
        await front.CloseAsync();
        return imageId;
    }

    private static async Task CheckSeparatorGlobalStylesAsync(IPage page, IPage front, long id)
    {
        const string endpoint = "/api/v1/admin/themes/active/separator-styles";
        var state = JsonNode.Parse(await (await page.APIRequest.GetAsync(endpoint)).TextAsync())!;
        var themeUrl = $"/api/v1/admin/themes/{state["theme"]!.GetValue<string>()}/settings";
        var previous = await (await page.APIRequest.GetAsync(themeUrl)).TextAsync();
        try
        {
            await page.ReloadAsync();
            await OpenBlockPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 4);
            await InsertHtmlBlockAsync(page, "分隔符");
            await OpenBlockPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 0);
            var advanced = await OpenAdvancedAsync(page);
            var css = advanced.GetByRole(AriaRole.Textbox, new() { Name = "额外 CSS" });
            await css.FillAsync("background-image:url(/unsafe.png)");
            await Assertions.Expect(css).ToHaveAttributeAsync("aria-invalid", "true");
            const string local = "opacity: 0.65;\nborder-bottom-style: dashed;";
            await css.FillAsync(local);
            await Assertions.Expect(page.Locator("#chapter")).ToHaveCSSAsync("opacity", "0.65");
            await OpenRowHtmlAsync(page, 0);
            var source = page.Locator("textarea.npe-block-html__source");
            var html = await source.InputValueAsync();
            Assert.Contains("has-custom-css", html, StringComparison.Ordinal);
            Assert.DoesNotContain("0.65", html, StringComparison.Ordinal);
            await ApplyHtmlAsync(page, html.Replace("></div>", " style=\"margin-top:23px\"></div>", StringComparison.Ordinal));
            await SelectTopLevelBlockAsync(page, 0);
            var open = page.GetByRole(AriaRole.Button, new() { Name = "全局应用", Exact = true });
            var modal = page.GetByRole(AriaRole.Dialog, new() { NameRegex = new Regex("全局应用.*分隔符") });
            await open.ClickAsync();
            var gradient = modal.GetByRole(AriaRole.Checkbox, new() { Name = "梯度", Exact = true });
            await Assertions.Expect(gradient).ToBeCheckedAsync();
            await CaptureEditorAsync(page, "separator-global", "review");
            await modal.PressAsync("Escape");
            await Assertions.Expect(open).ToBeFocusedAsync();
            async Task ApplyMarginAsync()
            {
                await open.ClickAsync();
                await gradient.UncheckAsync();
                await modal.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
            }
            await ApplyMarginAsync();
            await page.Locator(".npe-c-snackbar").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
            await ApplyMarginAsync();
            var pending = JsonNode.Parse(await (await page.APIRequest.GetAsync(endpoint)).TextAsync());
            Assert.True(JsonNode.DeepEquals(state, pending));
            await page.Keyboard.PressAsync("ControlOrMeta+s");
            var panel = page.Locator(".npe-site-changes");
            await Assertions.Expect(panel).ToBeVisibleAsync();
            await panel.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
            await page.Locator(".npe-app__header .npe-header__publish").ClickAsync();
            await CaptureEditorAsync(page, "separator-global", "save");
            await panel.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true }).ClickAsync();
            await Assertions.Expect(panel).ToHaveCountAsync(0);
            var attrs = JsonNode.Parse(await FetchBodyAsync(page, id))!["blocks"]![0]!["attrs"]!;
            Assert.Equal(local, attrs["customCss"]!.GetValue<string>());
            Assert.Null(attrs["customMarginTop"]);
            Assert.StartsWith("radial-gradient(", attrs["customGradient"]!.GetValue<string>(), StringComparison.Ordinal);
            var saved = JsonNode.Parse(await (await page.APIRequest.GetAsync(endpoint)).TextAsync())!;
            Assert.Equal("23px", saved["values"]!["marginTop"]!.GetValue<string>());
            await front.ReloadAsync();
            await Assertions.Expect(front.Locator("#chapter.has-custom-css")).ToHaveCSSAsync("margin-top", "23px");
            await Assertions.Expect(front.Locator("#chapter")).ToHaveCSSAsync("opacity", "0.65");
            await Assertions.Expect(front.Locator("hr.np-block-separator")).ToHaveCSSAsync("margin-top", "23px");
            await Assertions.Expect(front.Locator("hr.np-block-separator")).ToHaveCSSAsync("opacity", "1");
            await page.ReloadAsync();
            await Assertions.Expect(page.Locator("#chapter")).ToHaveCSSAsync("margin-top", "23px");
            await Assertions.Expect(page.Locator(".npe-doc > hr")).ToHaveCSSAsync("margin-top", "23px");
        }
        finally
        {
            // 还原共享验收站点的主题，后续作者场景从原始默认样式开始。
            await RestoreThemeSettingsAsync(page, themeUrl, previous);
        }
    }

    private static async Task RestoreThemeSettingsAsync(IPage page, string themeUrl, string previous) =>
        Assert.True(await page.EvaluateAsync<bool>("""
            async ([url,body]) => {
              const ctx=JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              return (await fetch(url,{method:'PUT',headers:{'Content-Type':'application/json',[ctx.csrf.header]:ctx.csrf.token},body})).ok;
            }
            """, new[] { themeUrl, previous }));

    private static async Task InsertHtmlBlockAsync(IPage page, string name)
    {
        await page.ClickAsync(".npe-header__inserter-toggle");
        var panel = page.Locator(".npe-ins");
        await panel.Locator(".npe-ins-search__input").FillAsync(name);
        await panel.Locator(".npe-ins-item", new LocatorLocatorOptions { HasText = name }).First.ClickAsync();
        await panel.GetByRole(AriaRole.Button, new() { Name = "关闭区块插入器", Exact = true }).ClickAsync();
        await Assertions.Expect(panel).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-header__inserter-toggle")).ToBeFocusedAsync();
        // 关闭插入器按外壳契约回到顶部开关；后续文字输入由场景显式返回正文。
        var document = page.Locator(".npe-doc[contenteditable=true]");
        await document.FocusAsync();
        await Assertions.Expect(document).ToBeFocusedAsync();
    }

    private static async Task OpenRowHtmlAsync(IPage page, int index)
    {
        await TopLevelBlockRow(page, index).GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "作为 HTML 编辑", Exact = true }).ClickAsync();
    }

    private static async Task ApplyHtmlAsync(IPage page, string draft)
    {
        await page.Locator("textarea.npe-block-html__source").FillAsync(draft);
        await ReturnVisualAsync(page);
    }

    private static Task ReturnVisualAsync(IPage page) => page.Locator(".npe-wbt")
        .GetByRole(AriaRole.Button, new() { Name = "可视化编辑", Exact = true }).ClickAsync();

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
        // 引用与新增的引文都匹配查询；继续输入明确目标，回车仍走真实键盘选择。
        await Assertions.Expect(menu.Locator(".npe-slash__text")).ToHaveTextAsync(["引用", "引文"]);
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveTextAsync("/引");
        await page.Keyboard.TypeAsync("用");
        await Assertions.Expect(menu.Locator("[role=option]")).ToHaveCountAsync(1);
        await Assertions.Expect(menu.GetByRole(AriaRole.Option, new() { Name = "引用", Exact = true }))
            .ToHaveAttributeAsync("aria-selected", "true");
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
        // 浏览器纵向移光标通过 selectionchange 同步；确认第一段选中后再发下一条命令。
        await Assertions.Expect(page.Locator(".npe-doc > p.npe-selected")).ToHaveTextAsync("第一段");

        var toolbar = page.Locator(".npe-wbt[role=toolbar]");
        // 同 WordPress：折叠光标导航保持输入态，Escape 后才恢复浮动工具栏。
        await Assertions.Expect(toolbar).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Escape");
        await ExpectVisibleAsync(toolbar);
        var switcher = toolbar.Locator(".npe-wbt__switcher button");
        await Assertions.Expect(switcher).ToHaveAttributeAsync("aria-label", "段落：更改区块类型或样式");
        await switcher.ClickAsync();
        var items = page.Locator("[role=menu] [role=menuitemradio]");
        await Assertions.Expect(items).ToHaveTextAsync(["段落", "标题", "列表", "引用", "引文", "预格式", "诗", "代码", "栏目", "详情"]);
        await items.Filter(new LocatorFilterOptions { HasText = "标题" }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync("第一段");
        await Assertions.Expect(page.Locator(".npe-live")).ToHaveTextAsync("已变成标题");

        await Assertions.Expect(switcher).ToHaveAttributeAsync("aria-label", "二级标题：更改区块类型或样式");
        await toolbar.Locator(".npe-wbt__mover-btn[aria-label=下移]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > *").First).ToHaveTextAsync("第二段");
        await Assertions.Expect(toolbar.Locator(".npe-wbt__mover-btn[aria-label=下移]")).ToBeDisabledAsync();

        // 用 Ctrl+Alt+↑ 上移，再用平台主修饰键加 Shift+D 重复一份
        await page.Keyboard.PressAsync("Control+Alt+ArrowUp");
        await Assertions.Expect(page.Locator(".npe-doc > *").First).ToHaveTextAsync("第一段");
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+d");
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveCountAsync(2);

        // 在块内只放光标，从工具栏把手拖到末段下方，移动完整标题且不生成副本。
        var firstHeading = page.Locator(".npe-doc > h2").First;
        await SelectInlineTextAsync(firstHeading, collapseAtEnd: true);
        await Assertions.Expect(firstHeading).ToHaveClassAsync(new Regex(@"\bnpe-selected\b"));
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

        // 插完面板不关（同 WordPress，可以接着插）；默认关闭常用分类，先验证普通分类。
        await panel.Locator("button[aria-label=重置搜索]").ClickAsync();
        await Assertions.Expect(panel.Locator(".npe-ins-search__input")).ToHaveValueAsync("");
        await Assertions.Expect(panel.Locator(".npe-ins__panel-title").First).ToHaveTextAsync("文字");
        await Assertions.Expect(panel.GetByRole(AriaRole.Heading, new() { Name = "最常用", Exact = true })).ToHaveCountAsync(0);

        // 经真实偏好设置开启常用分类，最近插入的分隔符应出现在该分类中。
        await page.Locator(".npe-more-menu > button").ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "偏好设置", Exact = true }).ClickAsync();
        var preferences = page.GetByRole(AriaRole.Dialog, new() { Name = "偏好设置", Exact = true });
        await preferences.GetByRole(AriaRole.Tab, new() { Name = "区块", Exact = true }).ClickAsync();
        var mostUsed = preferences.GetByRole(AriaRole.Switch, new() { Name = "显示最常用区块", Exact = true });
        await Assertions.Expect(mostUsed).Not.ToBeCheckedAsync();
        await mostUsed.CheckAsync();
        await Assertions.Expect(mostUsed).ToBeCheckedAsync();
        await preferences.GetByRole(AriaRole.Button, new() { Name = "关闭", Exact = true }).ClickAsync();
        await Assertions.Expect(preferences).ToHaveCountAsync(0);
        await Assertions.Expect(panel.Locator(".npe-ins__panel-title").First).ToHaveTextAsync("最常用");
        await Assertions.Expect(panel.GetByRole(AriaRole.Listbox, new() { Name = "最常用", Exact = true })
            .GetByRole(AriaRole.Option, new() { Name = "分隔符", Exact = true })).ToHaveCountAsync(1);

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

        await PressEditorAccessKeyAsync(page, "KeyO");
        var list = page.Locator(".npe-lv");
        await ExpectVisibleAsync(list);
        await Assertions.Expect(list.Locator("table[role=treegrid]")).ToHaveAttributeAsync("aria-label", "区块导航结构");
        var rows = list.Locator("tr[role=row]");
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Assertions.Expect(rows.Locator(".npe-lv__title")).ToHaveTextAsync(["标题一", "段落"]);
        await Assertions.Expect(rows.First).ToHaveAttributeAsync("aria-level", "1");

        await rows.First.Locator(".npe-lv__button").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));

        // 关掉概览：焦点回到顶栏触发按钮，画布选区和对应工具栏保持。
        await page.Locator(".npe-list-view-panel button[aria-label=关闭]").ClickAsync();
        await Assertions.Expect(list).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npe-header__overview-toggle")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));
        await Assertions.Expect(page.Locator(".npe-wbt__switcher button")).ToHaveAttributeAsync("aria-label", "二级标题：更改区块类型或样式");

        // —— 步骤：行内格式与链接（并进区块工具栏的「文字格式」一组） ——
        page = await OpenEditorAsync(session);
        await page.Keyboard.TypeAsync("加粗这段");
        await MoveEditorCaretAsync(page, "Shift+Home");
        // 输入态先在画布内记录鼠标基线，第二次真实移动恢复工具栏并保留文字选区。
        await page.Locator(".npe-doc > p").First.HoverAsync(new() { Position = new() { X = 4, Y = 4 } });
        await page.Locator(".npe-doc > p").First.HoverAsync(new() { Position = new() { X = 8, Y = 8 } });

        var formats = page.Locator(".npe-wbt__group--formats");
        await ExpectVisibleAsync(formats);
        await formats.Locator("button[aria-label=粗体]").ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc strong")).ToHaveTextAsync("加粗这段");
        await Assertions.Expect(formats.Locator("button[aria-label=粗体]")).ToHaveAttributeAsync("aria-pressed", "true");

        await page.Keyboard.PressAsync("ControlOrMeta+k");
        var popover = page.Locator(".npe-wlink[role=dialog]");
        await ExpectVisibleAsync(popover);
        // 后台的命令面板不该被同一个链接快捷键打开；地址框拿到焦点再打字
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
        foreach (var variant in new[] { "行列", "堆叠", "网格" })
            await Assertions.Expect(multi.GetByRole(AriaRole.Button, new() { Name = variant, Exact = true })).ToBeVisibleAsync();
        await multi.GetByRole(AriaRole.Button, new() { Name = "群组", Exact = true }).ClickAsync();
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
        await page.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^创建副本") }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group > p")).ToHaveTextAsync(["二", "三", "二", "三"]);
        await SaveDraftAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npe-doc > p")).ToHaveTextAsync("一");
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group > p")).ToHaveTextAsync(["二", "三", "二", "三"]);
    }
}
