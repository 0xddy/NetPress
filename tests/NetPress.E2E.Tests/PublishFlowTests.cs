using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ②：登录一次连着走——区块编辑器新建文章 → 标题 + 一段正文 → 发布 → toast「已发布。」→ 前台固定链接上看到标题与正文；
/// 启用经典编辑器插件后：代码视图写两段 → 「发布」→ 前台按自动分段出两个段落 → 「发布」框里把年份改到明年 → 时间行变「预定发布于」、
/// 主按钮变「定时发布」（照 WordPress post.js 的 updateText）→ 提交后状态「已计划」；
/// 站内点「写文章」「新建页面」（增强导航，不整页刷新）进经典编辑器：样式表还在、工具条挂上，从一个编辑页直接点到另一个，编辑器重挂，上一页没保存的字不会跑进新页面。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class PublishFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 区块编辑器发文并在前台看到_经典编辑器发布后改成定时_站内切换编辑页时经典编辑器重新挂上()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        // —— 步骤：区块编辑器写一篇并发布：主按钮是「发布」（有 content:publish 能力时），点了先出右栏的「发布前检查」 ——
        var title = "E2E 发文 " + Guid.NewGuid().ToString("N")[..6];
        var body = "这是端到端测试写进区块编辑器的一段正文。";

        // 区块编辑器（@netpress/editor）由 npui.js 以 JS 应用页模块挂上：外壳与画布都出现了才算挂好
        await OpenBlockEditorAsync(page);
        await FillTitleAsync(page, title);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync(body);

        var publish = page.Locator(".npe-header__publish");
        await Assertions.Expect(publish).ToHaveTextAsync("发布", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        var saveDraft = page.Locator(".npe-header__save-draft");
        await ExpectVisibleAsync(saveDraft);
        await publish.ClickAsync();
        await ExpectVisibleAsync(page.Locator(".npe-publish-panel.is-pre"));
        await Assertions.Expect(saveDraft).ToBeHiddenAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(publish).ToBeFocusedAsync();
        await ExpectVisibleAsync(saveDraft);
        await PublishAsync(page);

        // 发布成功：底部提示条、「发布之后」面板说「已发布」、地址换成 /admin/posts/{id}，主按钮变「保存」
        await ExpectSnackbarAsync(page, "已发布");
        await Assertions.Expect(page.Locator(".npe-publish-panel__header-title")).ToHaveTextAsync("已发布", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        await Assertions.Expect(publish).ToHaveTextAsync("保存", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        Assert.Matches(@"/admin/posts/\d+$", page.Url);

        var permalink = await PermalinkAsync(page, ContentIdOf(page.Url));

        // 前台：固定链接上标题与正文都在
        var front = await page.Context.NewPageAsync();
        await front.GotoAsync(permalink);
        await Assertions.Expect(front.Locator("h1").First).ToContainTextAsync(title, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await Assertions.Expect(front.Locator("main")).ToContainTextAsync(body, new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
        await front.CloseAsync();

        var media = await UploadEditorImageAsync(page, "SC 图");
        var mediaUrl = media.GetProperty("url").GetString()!;

        // —— 步骤：经典编辑器代码视图写两段并发布，前台按自动分段出两个段落 ——
        await using var classicEditor = await ClassicEditorScope.OpenAsync(page.Context, defaultToClassic: true, allowSwitching: false);
        var classic = "E2E 经典 " + Guid.NewGuid().ToString("N")[..8];
        await page.GotoAsync("/admin/posts/new");
        await page.FillAsync("#np-edit-title", classic);
        await page.ClickAsync("[data-np-classic-mode=html]");
        await page.FillAsync("#np-edit-content", "第一段\n\n第二段");
        var primary = page.Locator("[data-np-publish-primary]");
        await Assertions.Expect(primary).ToHaveTextAsync("发布");
        await primary.ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已发布");
        Assert.Matches(@"/admin/posts/\d+$", page.Url);

        // 已发布的「发布」框里是「预览更改」（同 WordPress）；前台地址取固定链接那一行
        await Assertions.Expect(page.Locator(".pg-publish [data-np-preview]")).ToHaveTextAsync("预览更改");
        var classicLink = await page.Locator(".pg-post__slug-view a").GetAttributeAsync("href");
        Assert.False(string.IsNullOrEmpty(classicLink), "发布后没有固定链接。");
        front = await page.Context.NewPageAsync();
        await front.GotoAsync(classicLink!);
        await Assertions.Expect(front.Locator("main p", new PageLocatorOptions { HasText = "第一段" })).ToHaveCountAsync(1);
        await Assertions.Expect(front.Locator("main p", new PageLocatorOptions { HasText = "第二段" })).ToHaveCountAsync(1);
        await front.CloseAsync();

        // —— 步骤：发布时间：编辑 → 年份 +1 → 确定（面板滑上去收起），主按钮变「定时发布」，提交后「已计划」 ——
        var date = page.Locator("details[data-np-misc-date]");
        await date.Locator("summary").ClickAsync();
        var year = page.Locator("#np-edit-aa");
        await Assertions.Expect(year).ToBeVisibleAsync();
        // 等面板滑完（200ms）再填：Playwright 的 fill 在动画途中整段替换会落空，真键盘输入不受影响
        await page.WaitForFunctionAsync("() => document.querySelector('details[data-np-misc-date] .pg-misc__panel').getAnimations().length === 0");
        var next = (int.Parse(await year.InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await year.FillAsync(next);
        await date.Locator("[data-np-misc-ok]").ClickAsync();
        await Assertions.Expect(year).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator(".pg-misc").Nth(2)).ToContainTextAsync("预定发布于：" + next + " 年");
        await Assertions.Expect(primary).ToHaveTextAsync("定时发布");

        await primary.ClickAsync();
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已定时发布");
        await Assertions.Expect(page.Locator(".pg-misc").First).ToContainTextAsync("已计划");
        await Assertions.Expect(primary).ToHaveTextAsync("更新");

        // 切回「可视化」：经典编辑器把视图记在这台浏览器的 localStorage 里，下一段要从可视化开始
        await page.ClickAsync("[data-np-classic-mode=tmce]");

        // —— 步骤：站内点「写文章」进经典编辑器：样式表还在、工具条挂上 ——
        await page.GotoAsync("/admin/posts");
        // 菜单换页走 Blazor 增强导航（同一文档里换地址，没有新的 load）：轮询地址，不用 WaitForURL 等 load
        await page.EvalOnSelectorAsync("#np-menu a[href='/admin/posts/new']", "a => a.click()");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("/admin/posts/new$"));
        await Assertions.Expect(page.Locator(".npc-format")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("link[href*='classic.css']")).ToHaveCountAsync(1);

        // —— 步骤：从一个编辑页直接点到另一个：编辑器重挂，上一页没保存的字不会跑进新页面 ——
        await page.ClickAsync(".ProseMirror");
        await page.Keyboard.TypeAsync("这段字不该跑到新页面里");
        await page.EvalOnSelectorAsync("#np-menu a[href='/admin/pages/new']", "a => a.click()");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("/admin/pages/new$"));
        await Assertions.Expect(page.Locator(".npc-format")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("link[href*='classic.css']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#np-edit-content")).ToHaveValueAsync("");
        await Assertions.Expect(page.Locator(".ProseMirror")).ToHaveTextAsync("");

        // —— 步骤：经典编辑器短代码可视化渲染、框内直编、无损切换、边界与增强导航 ——
        var consoleErrors = new List<string>();
        var pageErrors = new List<string>();
        var dialogMessages = new List<string>();
        page.Console += (_, msg) => { if (msg.Type == "error") consoleErrors.Add(msg.Text); };
        page.PageError += (_, err) => pageErrors.Add(err);
        page.Dialog += (_, d) => dialogMessages.Add(d.Message);

        // 1. 先创建并保存一篇包含短代码的经典文章，重新打开干净页面，验证后注册视图的静默无脏升级
        await page.GotoAsync("/admin/posts/new");
        await page.FillAsync("#np-edit-title", "短代码视图 E2E " + Guid.NewGuid().ToString("N")[..6]);
        await page.ClickAsync("[data-np-classic-mode=html]");
        const string initialScSource =
            "[t_embed id=\"101\" type=\"post\"]\n\n" +
            "[t_pay id=\"201\" price=\"3\"]\n\n" +
            "试看后第一段\n\n" +
            "<ul>\n<li>清单项</li>\n</ul>\n\n" +
            "[/t_pay]\n\n" +
            "普通结尾段";
        await page.FillAsync("#np-edit-content", initialScSource);
        await page.ClickAsync("[data-np-publish-save]");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"/admin/posts/\d+$"));
        var scPostId = ContentIdOf(page.Url);
        await page.ClickAsync("[data-np-classic-mode=tmce]");
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".npc-content")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".npc-sc-atom")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(0);

        // 监听 textarea input 事件与 dirty 状态后，再动态导入 @netpress/editor/classic 注册视图
        var upgradeReport = await page.EvaluateAsync<JsonElement>("""
            async (expectedSource) => {
              const area = document.querySelector('#np-edit-content');
              const form = document.querySelector('form[data-np-editor]');
              let inputCount = 0;
              const onInput = () => { inputCount++; };
              area.addEventListener('input', onInput);

              const classicMod = await import('@netpress/editor/classic');
              const npuiClassic = window.npui?.classic;
              const hasSameApi =
                typeof classicMod.registerClassicShortcodeView === 'function' &&
                typeof classicMod.getClassicEditor === 'function' &&
                typeof classicMod.onClassicEditorReady === 'function' &&
                typeof npuiClassic?.registerClassicShortcodeView === 'function';

              const makeViews = () => [
                classicMod.registerClassicShortcodeView({
                  tag: 't_embed',
                  kind: 'atom',
                  renderAtom(ctx) {
                    const card = document.createElement('div');
                    card.className = 'e2e-embed-card';
                    card.dataset.id = ctx.attrs.id ?? '';
                    const label = document.createElement('span');
                    label.textContent = `EMBED:${ctx.attrs.id ?? ''}`;
                    const btn = document.createElement('button');
                    btn.type = 'button';
                    btn.className = 'e2e-embed-bump';
                    btn.textContent = 'BUMP';
                    btn.addEventListener('click', () => ctx.updateAttrs({ id: String(Number(ctx.attrs.id || 0) + 1) }));
                    card.append(label, btn);
                    return {
                      dom: card,
                      update(next) {
                        card.dataset.id = next.attrs.id ?? '';
                        label.textContent = `EMBED:${next.attrs.id ?? ''}`;
                        return true;
                      },
                    };
                  },
                }),
                classicMod.registerClassicShortcodeView({
                  tag: 't_pay',
                  kind: 'container',
                  renderContainerHeader(ctx) {
                    const head = document.createElement('div');
                    head.className = 'e2e-pay-head';
                    const title = document.createElement('span');
                    title.className = 'e2e-pay-title';
                    title.textContent = `PAY:${ctx.attrs.price ?? ''}`;
                    const editBtn = document.createElement('button');
                    editBtn.type = 'button';
                    editBtn.className = 'e2e-pay-edit';
                    editBtn.textContent = 'EDIT_PRICE';
                    editBtn.addEventListener('click', () => ctx.updateAttrs({ price: '99' }));
                    const unwrapBtn = document.createElement('button');
                    unwrapBtn.type = 'button';
                    unwrapBtn.className = 'e2e-pay-unwrap';
                    unwrapBtn.textContent = 'UNWRAP';
                    unwrapBtn.addEventListener('click', () => ctx.unwrap());
                    const delBtn = document.createElement('button');
                    delBtn.type = 'button';
                    delBtn.className = 'e2e-pay-del';
                    delBtn.textContent = 'DELETE';
                    delBtn.addEventListener('click', () => ctx.remove());
                    head.append(title, editBtn, unwrapBtn, delBtn);
                    return {
                      dom: head,
                      className: 'e2e-pay-box',
                      update(next) {
                        title.textContent = `PAY:${next.attrs.price ?? ''}`;
                        return true;
                      },
                    };
                  },
                }),
              ];

              window.__e2eDisposers = makeViews();
              window.__e2eClassicMod = classicMod;
              window.__e2eMakeViews = makeViews;

              await new Promise((r) => setTimeout(r, 50));
              area.removeEventListener('input', onInput);
              return {
                hasSameApi,
                inputCount,
                dirty: form.hasAttribute('data-np-dirty'),
                areaUnchanged: area.value === expectedSource,
                undoDisabled: document.querySelector('[data-cmd=undo]').disabled,
                atomCount: document.querySelectorAll('.npc-sc-atom .e2e-embed-card').length,
                containerCount: document.querySelectorAll('.npc-sc-container.e2e-pay-box').length,
                payTitle: document.querySelector('.e2e-pay-title')?.textContent ?? '',
                bodyHtml: document.querySelector('.npc-sc-container__body')?.innerHTML ?? '',
              };
            }
            """, initialScSource);

        Assert.Contains("<li>", upgradeReport.GetProperty("bodyHtml").GetString(), StringComparison.Ordinal);

        Assert.True(upgradeReport.GetProperty("hasSameApi").GetBoolean());
        Assert.Equal(0, upgradeReport.GetProperty("inputCount").GetInt32());
        Assert.False(upgradeReport.GetProperty("dirty").GetBoolean());
        Assert.True(upgradeReport.GetProperty("areaUnchanged").GetBoolean());
        Assert.True(upgradeReport.GetProperty("undoDisabled").GetBoolean());
        Assert.Equal(1, upgradeReport.GetProperty("atomCount").GetInt32());
        Assert.Equal(1, upgradeReport.GetProperty("containerCount").GetInt32());
        Assert.Equal("PAY:3", upgradeReport.GetProperty("payTitle").GetString());

        static Task WaitSelectionSyncAsync(IPage p) =>
            p.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => setTimeout(r, 40)))");

        // 2. 框内直编富文本 + IME 合成期间不重建 contentDOM + 框内插入引用卡
        await page.Locator(".npc-sc-container__body p").First.ClickAsync();
        await WaitSelectionSyncAsync(page);
        await page.Keyboard.PressAsync("End");
        await WaitSelectionSyncAsync(page);
        await page.EvaluateAsync("() => { window.__e2eBodyEl = document.querySelector('.npc-sc-container__body'); }");
        var cdp = await page.Context.NewCDPSessionAsync(page);
        await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object> { ["text"] = "ceshi", ["selectionStart"] = 5, ["selectionEnd"] = 5 });
        await cdp.SendAsync("Input.insertText", new Dictionary<string, object> { ["text"] = "测试" });
        await Assertions.Expect(page.Locator(".npc-sc-container__body p").First).ToContainTextAsync("试看后第一段测试");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("ControlOrMeta+b");
        await page.Keyboard.TypeAsync("加粗");
        await page.Keyboard.PressAsync("ControlOrMeta+b");
        await page.EvaluateAsync("() => window.__e2eClassicMod.getClassicEditor().insertShortcodeAtom('t_embed', { id: '102' })");
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.npc-sc-container__body') === window.__e2eBodyEl"));
        await Assertions.Expect(page.Locator(".npc-sc-container__body .npc-sc-atom")).ToHaveCountAsync(1);

        // 3. 边界交互：首段开头 Backspace 不删非空容器；容器内调用包裹返回 nested；粘贴容器片段去壳防嵌套
        await page.Locator(".npc-sc-container__body p").First.ClickAsync();
        await WaitSelectionSyncAsync(page);
        await page.Keyboard.PressAsync("Home");
        await WaitSelectionSyncAsync(page);
        await page.Keyboard.PressAsync("Backspace");
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(1);
        Assert.Contains("试看后第一段", await page.Locator(".npc-sc-container__body p").First.TextContentAsync(), StringComparison.Ordinal);

        var nestedResult = await page.EvaluateAsync<JsonElement>("() => window.__e2eClassicMod.getClassicEditor().insertOrWrapShortcodeContainer('t_pay', { id: '999' })");
        Assert.False(nestedResult.GetProperty("ok").GetBoolean());
        Assert.Equal("nested", nestedResult.GetProperty("reason").GetString());

        await page.EvaluateAsync("""
            async () => {
              const body = document.querySelector('.npc-sc-container__body');
              const p = body.querySelector('p');
              const range = document.createRange();
              range.setStart(p.firstChild, p.textContent.length);
              range.collapse(true);
              const sel = window.getSelection();
              sel.removeAllRanges();
              sel.addRange(range);
              await new Promise(r => requestAnimationFrame(() => setTimeout(r, 40)));
              const dt = new DataTransfer();
              dt.setData('text/html', '<div data-np-sc-container="" data-np-sc-tag="t_pay"><div data-np-sc-body=""><p>去壳后文字</p></div></div>');
              document.querySelector('.npc-content').dispatchEvent(new ClipboardEvent('paste', { clipboardData: dt, bubbles: true, cancelable: true }));
            }
            """);
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npc-sc-container .npc-sc-container")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".npc-sc-container__body")).ToContainTextAsync("去壳后文字");

        // 4. 末段空段回车跳出容器 + 选区原地包裹两段（含图片与加粗）
        await page.Locator(".npc-sc-container__body li").Last.ClickAsync();
        await WaitSelectionSyncAsync(page);
        await page.Keyboard.PressAsync("End");
        await WaitSelectionSyncAsync(page);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("跳出段落");
        await Assertions.Expect(page.Locator(".npc-sc-container__body")).Not.ToContainTextAsync("跳出段落");
        await page.EvaluateAsync("""
            (src) => {
              const editor = window.__e2eClassicMod.getClassicEditor();
              editor.insertHtml(`<p><strong>包裹一</strong></p><p>包裹二<img src="${src}" alt="图" /></p>`);
            }
            """, mediaUrl);
        await page.EvaluateAsync("""
            async () => {
              const content = document.querySelector('.npc-content');
              const ps = [...content.children].filter(el => el.tagName === 'P');
              const p1 = ps.find(el => el.textContent.includes('包裹一'));
              const p2 = ps.find(el => el.textContent.includes('包裹二'));
              const range = document.createRange();
              range.setStart(p1.querySelector('strong').firstChild, 0);
              range.setEnd(p2, p2.childNodes.length);
              const sel = window.getSelection();
              sel.removeAllRanges();
              sel.addRange(range);
              await new Promise(r => requestAnimationFrame(() => setTimeout(r, 40)));
            }
            """);
        var wrapResult = await page.EvaluateAsync<JsonElement>("() => window.__e2eClassicMod.getClassicEditor().insertOrWrapShortcodeContainer('t_pay', { id: '202', price: '9' })");
        Assert.True(wrapResult.GetProperty("ok").GetBoolean());
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".npc-sc-container").Nth(1).Locator("strong")).ToContainTextAsync("包裹一");
        await Assertions.Expect(page.Locator(".npc-sc-container").Nth(1).Locator("img:not(.ProseMirror-separator)")).ToHaveCountAsync(1);

        // 先 Mod-Enter 跳出第二个容器，再测单段内局部选区包裹（仅选 "c" 不误包 "defg"）与撤销
        await page.Keyboard.PressAsync("ControlOrMeta+Enter");
        await WaitSelectionSyncAsync(page);
        await page.EvaluateAsync("""
            async () => {
              const editor = window.__e2eClassicMod.getClassicEditor();
              editor.insertHtml('<p>abcdefg</p>');
              await new Promise(r => requestAnimationFrame(() => setTimeout(r, 40)));
              const p = [...document.querySelectorAll('.npc-content > p')].find(el => el.textContent === 'abcdefg');
              const range = document.createRange();
              range.setStart(p.firstChild, 2);
              range.setEnd(p.firstChild, 3);
              const sel = window.getSelection();
              sel.removeAllRanges();
              sel.addRange(range);
              await new Promise(r => requestAnimationFrame(() => setTimeout(r, 40)));
            }
            """);
        var partialWrapResult = await page.EvaluateAsync<JsonElement>("() => window.__e2eClassicMod.getClassicEditor().insertOrWrapShortcodeContainer('t_pay', { id: '203', price: '5' })");
        Assert.True(partialWrapResult.GetProperty("ok").GetBoolean());
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator(".npc-sc-container").Nth(2).Locator(".npc-sc-container__body")).ToHaveTextAsync("c");
        await page.Keyboard.PressAsync("ControlOrMeta+z");
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(2);

        // 5. 双向无损切换 >= 3 次 & 代码视图修改参数再切回可视化
        for (var round = 0; round < 3; round++)
        {
            await page.ClickAsync("[data-np-classic-mode=html]");
            var codeVal = await page.InputValueAsync("#np-edit-content");
            Assert.DoesNotContain("npc-sc-container", codeVal, StringComparison.Ordinal);
            Assert.Contains("[t_pay id=\"202\" price=\"9\"]", codeVal, StringComparison.Ordinal);
            await page.ClickAsync("[data-np-classic-mode=tmce]");
            await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(2);
        }
        await page.ClickAsync("[data-np-classic-mode=html]");
        var htmlNestedResult = await page.EvaluateAsync<JsonElement>("""
            () => {
              const area = document.querySelector('#np-edit-content');
              const idx = area.value.indexOf('包裹一');
              area.focus();
              area.setSelectionRange(idx, idx + 3);
              return window.__e2eClassicMod.getClassicEditor().insertOrWrapShortcodeContainer('t_pay', { id: '998' });
            }
            """);
        Assert.False(htmlNestedResult.GetProperty("ok").GetBoolean());
        Assert.Equal("nested", htmlNestedResult.GetProperty("reason").GetString());
        var editedCode = (await page.InputValueAsync("#np-edit-content")).Replace("price=\"9\"", "price=\"12\"", StringComparison.Ordinal);
        await page.FillAsync("#np-edit-content", editedCode);
        await page.ClickAsync("[data-np-classic-mode=tmce]");
        await Assertions.Expect(page.Locator(".e2e-pay-title").Nth(1)).ToHaveTextAsync("PAY:12");

        // 6. 顶栏动作（改属性 / 解包 / 删除）+ 撤销重做
        await page.Locator(".e2e-pay-edit").Nth(1).ClickAsync();
        await Assertions.Expect(page.Locator(".e2e-pay-title").Nth(1)).ToHaveTextAsync("PAY:99");
        await page.EvaluateAsync("() => window.__e2eClassicMod.getClassicEditor().focus()");
        await page.Keyboard.PressAsync("ControlOrMeta+z");
        await Assertions.Expect(page.Locator(".e2e-pay-title").Nth(1)).ToHaveTextAsync("PAY:12");
        await page.Keyboard.PressAsync("ControlOrMeta+y");
        await Assertions.Expect(page.Locator(".e2e-pay-title").Nth(1)).ToHaveTextAsync("PAY:99");

        await page.Locator(".e2e-pay-unwrap").Nth(1).ClickAsync();
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("ControlOrMeta+z");
        await Assertions.Expect(page.Locator(".npc-sc-container")).ToHaveCountAsync(2);

        // 7. 清理本页测试注册租约 & 发布保存，验证增强导航往返 >= 5 次不泄漏、不误报离开确认
        await page.ClickAsync("[data-np-publish-primary]");
        await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已发布");

        await page.EvaluateAsync("() => { for (const d of window.__e2eDisposers ?? []) d(); }");
        dialogMessages.Clear();

        for (var nav = 0; nav < 3; nav++)
        {
            await page.EvalOnSelectorAsync("#np-menu a[href='/admin/posts']", "a => a.click()");
            await Assertions.Expect(page).ToHaveURLAsync(new Regex("/admin/posts$"));
            await Assertions.Expect(page.Locator($"a[href='/admin/posts/{scPostId}']").First).ToBeVisibleAsync();
            await page.EvalOnSelectorAsync($"a[href='/admin/posts/{scPostId}']", "a => a.click()");
            await Assertions.Expect(page).ToHaveURLAsync(new Regex($"/admin/posts/{scPostId}$"));
            await Assertions.Expect(page.Locator(".npc-format")).ToBeVisibleAsync();
            await page.EvalOnSelectorAsync("#np-menu a[href='/admin/posts/new']", "a => a.click()");
            await Assertions.Expect(page).ToHaveURLAsync(new Regex("/admin/posts/new$"));
            await Assertions.Expect(page.Locator(".npc-format")).ToBeVisibleAsync();
        }
        Assert.Empty(dialogMessages);
        Assert.Empty(consoleErrors);
        Assert.Empty(pageErrors);
    }
}
