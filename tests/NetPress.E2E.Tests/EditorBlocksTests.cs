using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 核心区块体验（38 第 7 周），登录一次连着走：用编辑器排一个落地页——上传图片并写说明、三栏预设、表格（Tab 走格、表头）、
/// 按钮链接、分隔符——发布后前台按核心基础样式渲染；再新开一篇：嵌入填地址出预览、图库上传出格子，发布后前台是 iframe 与网格。
/// 43 起外壳照 WordPress 重做：插入器在左次栏（<c>.npe-ins</c>），区块工具栏是 <c>.npe-wbt</c>，区块自己的那段控件在 <c>.npe-wbt__slot</c> 里。
/// </summary>
public sealed class EditorBlocksTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>同站点文章缩小视图：入口、只读区段选择、移动、样板入口与保存重开。</summary>
    private async Task CheckSectionOverviewAsync(IPage page)
    {
        await page.SetViewportSizeAsync(1440, 900);
        var directory = Path.Combine(RepoPaths.Artifacts, "zoom-netpress");
        Directory.CreateDirectory(directory);
        try
        {
            await OpenBlockEditorAsync(page);
            var zoom = page.GetByRole(AriaRole.Button, new() { Name = "缩小", Exact = true });
            await Assertions.Expect(zoom).ToHaveCountAsync(0);
            // 数据准备通过当前真实宿主 API；后续编辑只经产品界面和键盘。
            var id = await page.EvaluateAsync<long>("""
                async () => {
                  const ctx = JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
                  const response = await fetch(ctx.apiBase + '/content/post', {
                    method: 'POST', headers: { 'Content-Type': 'application/json', [ctx.csrf.header]: ctx.csrf.token },
                    body: JSON.stringify({title:'文章缩小验收',status:'draft',body:{v:1,blocks:[
                      {id:'zoommain',type:'core/group',attrs:{tagName:'div'},children:[
                        {id:'zoomsect1',type:'core/group',attrs:{tagName:'section',padding:'40'},children:[
                          {id:'zoompara1',type:'core/paragraph',attrs:{text:'第一节正文'}}]},
                        {id:'zoomsect2',type:'core/group',attrs:{tagName:'section',padding:'40'},children:[
                          {id:'zoompara2',type:'core/paragraph',attrs:{text:'第二节正文'}}]}
                      ]}
                    ]}})
                  });
                  if (!response.ok) throw new Error(await response.text());
                  return (await response.json()).id;
                }
                """);
            await page.GotoAsync($"/admin/content/post/{id}?editor=block");
            await Assertions.Expect(zoom).ToHaveCountAsync(0);
            // 作者从普通分组的高级设置建立 main；入口不能仅依赖 API 预置数据。
            await OpenBlockPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 0);
            var advanced = page.Locator(".npe-block-tab summary").GetByText("高级", new() { Exact = true });
            await advanced.ClickAsync();
            var element = page.GetByRole(AriaRole.Combobox, new() { Name = "HTML 元素", Exact = true });
            await Assertions.Expect(element).ToHaveValueAsync("div");
            await element.SelectOptionAsync("main");
            await element.ScrollIntoViewIfNeededAsync();
            await CaptureViewportAsync(page, "zoom-netpress", "html-element-main.png");
            await Assertions.Expect(page.Locator(".npe-doc > main")).ToHaveCountAsync(1);
            await Assertions.Expect(zoom).ToBeVisibleAsync();
            await page.Locator(".npe-doc main > section p").First.ClickAsync();
            await page.Locator(".npe-breadcrumb__button").Filter(new() { HasText = "组" }).Last.ClickAsync();
            if (await element.CountAsync() == 0)
                await advanced.ClickAsync();
            await Assertions.Expect(element).ToHaveValueAsync("section");
            await Assertions.Expect(element.Locator("option[value=main]")).ToBeDisabledAsync();
            await element.ScrollIntoViewIfNeededAsync();
            await CaptureViewportAsync(page, "zoom-netpress", "html-element.png");
            await page.Locator(".npe-list-view-panel button[aria-label=关闭]").ClickAsync();
            await SaveDraftAsync(page);
            var original = await FetchBodyAsync(page, id);
            await page.SetViewportSizeAsync(959, 900);
            await Assertions.Expect(zoom).ToHaveCountAsync(0);
            await page.SetViewportSizeAsync(960, 900);
            await Assertions.Expect(zoom).ToBeVisibleAsync();
            await page.SetViewportSizeAsync(1440, 900);
            await Assertions.Expect(zoom).ToBeVisibleAsync();
            await CaptureViewportAsync(page, "zoom-netpress", "before.png");
            await zoom.ClickAsync();
            var canvas = page.Locator(".npe-app__canvas");
            var sections = page.Locator(".npe-overview-section");
            await Assertions.Expect(canvas).ToHaveClassAsync(new Regex("is-zoomed-out"));
            await Assertions.Expect(sections).ToHaveCountAsync(2);
            await Assertions.Expect(page.Locator(".npe-wbt")).ToHaveCountAsync(0);
            await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
            Assert.True(await page.Locator(".npe-doc").EvaluateAsync<bool>("el => !!el.closest('[inert]')"));
            await CaptureViewportAsync(page, "zoom-netpress", "active.png");
            // 真正的视口缩放触发 ResizeObserver，记录量测和包装元素，便于定位零尺寸控制层。
            await page.SetViewportSizeAsync(1439, 900);
            await page.SetViewportSizeAsync(1440, 900);
            var metrics = await page.Locator(".npe-app__frame").EvaluateAsync<JsonElement>("""
                el => {
                  const box=n=>{const r=n.getBoundingClientRect(),s=getComputedStyle(n);return {
                    tag:n.tagName,class:n.className,display:s.display,inline:n.getAttribute('style'),
                    width:n.offsetWidth,height:n.offsetHeight,rect:{x:r.x,y:r.y,width:r.width,height:r.height}}};
                  const s=getComputedStyle(el),doc=el.querySelector('.npe-doc'),r=doc.getBoundingClientRect();
                  return {viewport:{width:innerWidth,height:innerHeight},scale:s.getPropertyValue('--npe-overview-scale'),
                    frameWidth:el.clientWidth,documentWidth:doc.offsetWidth,renderedWidth:r.width,
                    body:box(document.body),frame:box(el),host:box(el.querySelector('.npe-canvas')),
                    groups:[...doc.querySelectorAll('main,main > *,section,section p')].map(box),
                    sections:[...el.querySelectorAll('.npe-overview-section')].map(box)};
                }
                """);
            await File.WriteAllTextAsync(Path.Combine(directory, "metrics.json"), metrics.GetRawText(), TestContext.Current.CancellationToken);
            Assert.True(metrics.GetProperty("renderedWidth").GetDouble() < metrics.GetProperty("documentWidth").GetDouble());
            await sections.First.ClickAsync(new() { Position = new() { X = 300, Y = 10 } });
            await Assertions.Expect(sections.First).ToHaveAttributeAsync("aria-pressed", "true");
            await Assertions.Expect(page.Locator(".npe-wbt")).ToBeVisibleAsync();
            // 当前主题提供区段样式，原生随机样式入口应可用；此处仅检查入口，保留后续拖放场景的原始正文。
            await Assertions.Expect(page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "随机排列样式", Exact = true })).ToBeVisibleAsync();
            await CaptureViewportAsync(page, "zoom-netpress", "selected.png");
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(canvas).ToHaveClassAsync(new Regex("is-zoomed-out"));
            Assert.Equal(original, await FetchBodyAsync(page, id));
            await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
            // 两次由真实工具栏把手发起 HTML5 拖放，分别落在兄弟区段底部和顶部；逐次撤销恢复。
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await sections.Nth(attempt).ClickAsync(new() { Position = new() { X = 300, Y = 10 } });
                var target = sections.Nth(1 - attempt);
                var targetBox = await target.BoundingBoxAsync();
                Assert.NotNull(targetBox);
                await page.Locator(".npe-wbt__drag").DragToAsync(target, new()
                {
                    TargetPosition = new() { X = 300, Y = attempt == 0 ? targetBox.Height - 2 : 2 },
                });
                await Assertions.Expect(page.Locator(".npe-doc main > section p")).ToHaveTextAsync(["第二节正文", "第一节正文"]);
                await Assertions.Expect(sections).ToHaveCountAsync(2);
                await page.WaitForFunctionAsync("() => document.querySelector('.npe-doc').getAnimations({ subtree: true }).length === 0");
                await CaptureViewportAsync(page, "zoom-netpress", $"drag-{attempt + 1}.png");
                await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
                await Assertions.Expect(page.Locator(".npe-doc main > section p")).ToHaveTextAsync(["第一节正文", "第二节正文"]);
            }
            await sections.First.ClickAsync(new() { Position = new() { X = 300, Y = 10 } });
            await page.Locator(".npe-wbt").GetByRole(AriaRole.Button, new() { Name = "下移", Exact = true }).ClickAsync();
            await Assertions.Expect(page.Locator(".npe-doc main > section p")).ToHaveTextAsync(["第二节正文", "第一节正文"]);
            await page.WaitForFunctionAsync("() => document.querySelector('.npe-doc').getAnimations({ subtree: true }).length === 0");
            await CaptureViewportAsync(page, "zoom-netpress", "moved.png");
            await File.WriteAllTextAsync(Path.Combine(directory, "moved-metrics.json"),
                await page.EvaluateAsync<string>("""
                    () => JSON.stringify([...document.querySelectorAll('.npe-overview-section,.npe-doc main > *')].map(n=>{
                      const r=n.getBoundingClientRect();return {tag:n.tagName,text:n.textContent,style:n.getAttribute('style'),
                        rect:{x:r.x,y:r.y,width:r.width,height:r.height},animations:n.getAnimations().map(a=>a.playState)};
                    }))
                    """), TestContext.Current.CancellationToken);
            await sections.First.ClickAsync(new() { Position = new() { X = 300, Y = 10 } });
            await page.Locator(".npe-overview-pattern").ClickAsync();
            var panel = page.Locator(".npe-ins");
            await Assertions.Expect(panel.GetByRole(AriaRole.Tab, new() { Name = "区块样板", Exact = true })).ToHaveAttributeAsync("aria-selected", "true");
            await panel.Locator(".npe-ins-search__input").FillAsync("Hero, full width image");
            await panel.GetByRole(AriaRole.Option, new() { Name = "Hero, full width image", Exact = true }).ClickAsync();
            await Assertions.Expect(page.Locator(".npe-doc main > :nth-child(2)")).ToContainTextAsync("Tell your story");
            await Assertions.Expect(page.Locator(".npe-doc main > :first-child p")).ToHaveTextAsync("第二节正文");
            await Assertions.Expect(page.Locator(".npe-doc main > :last-child p")).ToHaveTextAsync("第一节正文");
            await CaptureViewportAsync(page, "zoom-netpress", "patterns.png");
            await panel.GetByRole(AriaRole.Button, new() { Name = "关闭区块插入器" }).ClickAsync();
            await sections.Last.DblClickAsync(new() { Position = new() { X = 300, Y = 10 } });
            await Assertions.Expect(canvas).Not.ToHaveClassAsync(new Regex("is-zoomed-out"));
            var zoomShortcut = await UsesAppleKeyboardAsync(page) ? "Meta+Shift+Digit0" : "Control+Alt+Shift+Digit0";
            await page.Keyboard.PressAsync(zoomShortcut);
            await Assertions.Expect(canvas).ToHaveClassAsync(new Regex("is-zoomed-out"));
            await page.Keyboard.PressAsync(zoomShortcut);
            await Assertions.Expect(canvas).Not.ToHaveClassAsync(new Regex("is-zoomed-out"));
            await SaveDraftAsync(page);
            await page.ReloadAsync();
            await Assertions.Expect(page.Locator(".npe-doc main > :nth-child(2)")).ToContainTextAsync("Tell your story");
            await Assertions.Expect(page.Locator(".npe-doc main > section p")).ToHaveTextAsync(["第二节正文", "第一节正文"]);
            using var saved = JsonDocument.Parse(await FetchBodyAsync(page, id));
            var main = saved.RootElement.GetProperty("blocks")[0];
            Assert.Equal("main", main.GetProperty("attrs").GetProperty("tagName").GetString());
            Assert.Equal(new[] { "zoomsect2", "zoomsect1" }, main.GetProperty("children").EnumerateArray().Where(b => b.GetProperty("id").GetString()!.StartsWith("zoomsect", StringComparison.Ordinal)).Select(b => b.GetProperty("id").GetString()));
            Assert.All(main.GetProperty("children").EnumerateArray().Where(b => b.GetProperty("id").GetString()!.StartsWith("zoomsect", StringComparison.Ordinal)), b => Assert.Equal("section", b.GetProperty("attrs").GetProperty("tagName").GetString()));
            await CaptureViewportAsync(page, "zoom-netpress", "reopened.png");
            await CheckGroupPositionAsync(page, id);
            await File.WriteAllTextAsync(Path.Combine(directory, "success.log"), $"{TimeProvider.System.GetUtcNow():O} Chromium {page.Context.Browser!.Version}：UI设置main及重复main禁用、无 main/窄视口隐藏、缩小、只读、初始/选中工具栏、无脏变、Escape 保持、下移、无样式隐藏、样板插在选中区段后、双击/快捷键退出、保存重开语义顺序、两次工具栏原生拖放及逐次撤销通过。", TestContext.Current.CancellationToken);
        }
        catch
        {
            await CaptureViewportAsync(page, "zoom-netpress", "failure.png");
            throw;
        }
    }

    /// <summary>复用缩小文章验证位置控件、持久化及匿名访客在长文中的真实粘滞边界。</summary>
    private async Task CheckGroupPositionAsync(IPage page, long id)
    {
        const string artifacts = "group-position-netpress";
        var directory = Path.Combine(RepoPaths.Artifacts, artifacts);
        Directory.CreateDirectory(directory);
        try
        {
            // 只准备滚动所需正文与定位锚点；位置属性全部由下面的真实作者界面写入。
            await page.EvaluateAsync("""
                async id => {
                  const ctx=JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
                  const url=ctx.apiBase+'/content/post/'+id;
                  const read=await fetch(url);
                  if(!read.ok) throw new Error(await read.text());
                  const post=await read.json(), main=post.body.blocks[0];
                  main.attrs.anchor='position-parent';
                  main.children.find(b=>b.id==='zoomsect2').attrs.anchor='position-target';
                  const paragraphs=(prefix,count)=>Array.from({length:count},(_,i)=>({
                    id:prefix+i,type:'core/paragraph',attrs:{text:prefix+' '+i+' '+
                      '长文滚动验证：分组从正文位置到达顶部，在父容器末端释放。'.repeat(5)}}));
                  main.children.find(b=>b.id==='zoomsect1').children.push(...paragraphs('父容器正文',35));
                  post.body.blocks=[...paragraphs('前导正文',8),main,...paragraphs('后续正文',18)];
                  const response=await fetch(url,{method:'PUT',headers:{'Content-Type':'application/json',
                    [ctx.csrf.header]:ctx.csrf.token},body:JSON.stringify({title:post.title,status:'draft',body:post.body})});
                  if(!response.ok) throw new Error(await response.text());
                }
                """, id);
            await page.ReloadAsync();
            await OpenBlockPanelsAsync(page);
            var target = page.Locator(".npe-doc #position-target");
            await target.Locator("p").First.ClickAsync();
            await page.Locator(".npe-breadcrumb__button").Filter(new() { HasText = "组" }).Last.ClickAsync();
            var position = page.Locator(".npe-position");
            var combo = position.GetByRole(AriaRole.Combobox, new() { Name = "位置", Exact = true });
            await Assertions.Expect(combo).ToHaveCountAsync(0);
            await position.GetByRole(AriaRole.Button).ClickAsync();
            var menuItem = page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 位置", Exact = true });
            await Assertions.Expect(menuItem).ToHaveAttributeAsync("aria-checked", "false");
            await menuItem.ClickAsync();
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(combo).ToHaveTextAsync("选择");
            await combo.ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Option, new() { Name = "默认", Exact = true })).ToHaveAttributeAsync("aria-selected", "true");
            await page.GetByRole(AriaRole.Option, new() { Name = "置顶（跟随滚动）", Exact = true }).ClickAsync();
            await Assertions.Expect(target).ToHaveCSSAsync("position", "sticky");
            await Assertions.Expect(position.Locator(".npe-position__help")).ToContainTextAsync("组");
            await CaptureViewportAsync(page, artifacts, "regular-sticky.png");
            await position.GetByRole(AriaRole.Button).First.ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "隐藏并重置 位置", Exact = true }))
                .ToHaveAttributeAsync("aria-checked", "true");
            await page.GetByRole(AriaRole.Menuitem, new() { Name = "重置全部", Exact = true }).ClickAsync();
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(combo).ToHaveCountAsync(0);
            await Assertions.Expect(target).Not.ToHaveClassAsync(new Regex("is-position-sticky"));
            await SaveDraftAsync(page);
            using (var reset = JsonDocument.Parse(await FetchBodyAsync(page, id)))
            {
                var attrs = Descendants(reset.RootElement.GetProperty("blocks")).Single(b => b.GetProperty("id").GetString() == "zoomsect2").GetProperty("attrs");
                Assert.True(!attrs.TryGetProperty("position", out var value) || value.GetString() == "default");
            }

            await page.Locator(".npe-list-view-panel button[aria-label=关闭]").ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "缩小", Exact = true }).ClickAsync();
            await page.Locator(".npe-overview-section").First.ClickAsync(new() { Position = new() { X = 300, Y = 10 } });
            await position.GetByRole(AriaRole.Button).ClickAsync();
            await page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "显示 位置", Exact = true }).ClickAsync();
            await page.Keyboard.PressAsync("Escape");
            await combo.ClickAsync();
            await page.GetByRole(AriaRole.Option, new() { Name = "置顶（跟随滚动）", Exact = true }).ClickAsync();
            await Assertions.Expect(target).ToHaveClassAsync(new Regex("is-position-sticky"));
            await Assertions.Expect(target).ToHaveCSSAsync("position", "static");
            await CaptureViewportAsync(page, artifacts, "zoom-sticky.png");
            await page.GetByRole(AriaRole.Button, new() { Name = "缩小", Exact = true }).ClickAsync();
            await SaveDraftAsync(page);
            await page.ReloadAsync();
            await OpenBlockPanelsAsync(page);
            await target.Locator("p").First.ClickAsync();
            await page.Locator(".npe-breadcrumb__button").Filter(new() { HasText = "组" }).Last.ClickAsync();
            await Assertions.Expect(combo).ToHaveTextAsync("置顶（跟随滚动）");
            await Assertions.Expect(target).ToHaveCSSAsync("position", "sticky");
            using (var saved = JsonDocument.Parse(await FetchBodyAsync(page, id)))
                Assert.Equal("sticky", Descendants(saved.RootElement.GetProperty("blocks")).Single(b => b.GetProperty("id").GetString() == "zoomsect2").GetProperty("attrs").GetProperty("position").GetString());
            await CaptureViewportAsync(page, artifacts, "reopened.png");
            await PublishAsync(page);
            var permalink = await PermalinkAsync(page, id);
            await using var guest = await VisitAsync();
            var front = guest.Page;
            front.SetDefaultTimeout(Timeout);
            await front.GotoAsync(permalink);
            var sticky = front.Locator("#position-target");
            await Assertions.Expect(sticky).ToHaveCSSAsync("position", "sticky");
            await Assertions.Expect(sticky).ToHaveCSSAsync("top", "0px");
            var measurements = new List<JsonElement>();
            async Task<JsonElement> MeasureAsync(string stage)
            {
                var metrics = await sticky.EvaluateAsync<JsonElement>("""
                    (el,stage)=>{const r=el.getBoundingClientRect(),p=el.parentElement.getBoundingClientRect(),s=getComputedStyle(el);
                      return {stage,scrollY,scrollHeight:document.documentElement.scrollHeight,viewport:innerHeight,
                        top:r.top,bottom:r.bottom,height:r.height,parentTop:p.top,parentBottom:p.bottom,
                        position:s.position,inset:s.top,overflow:getComputedStyle(el.parentElement).overflow};}
                    """, stage);
                measurements.Add(metrics);
                return metrics;
            }
            // 鼠标滚轮驱动浏览器正常滚动，只有读取 DOM 几何值，没有改样式或滚动位置。
            await front.Mouse.MoveAsync(1100, 500);
            var normal = await MeasureAsync("normal");
            Assert.True(normal.GetProperty("top").GetDouble() > 100);
            await CaptureViewportAsync(front, artifacts, "visitor-normal.png");
            await front.Mouse.WheelAsync(0, (float)normal.GetProperty("top").GetDouble() + 200);
            await front.WaitForFunctionAsync("() => Math.abs(document.querySelector('#position-target').getBoundingClientRect().top) < 2");
            var pinned = await MeasureAsync("pinned");
            Assert.True(pinned.GetProperty("scrollY").GetDouble() > normal.GetProperty("scrollY").GetDouble());
            Assert.True(pinned.GetProperty("parentBottom").GetDouble() > pinned.GetProperty("height").GetDouble() + 100);
            await CaptureViewportAsync(front, artifacts, "visitor-pinned.png");
            await front.Mouse.WheelAsync(0, 250);
            await front.WaitForFunctionAsync("y => scrollY > y + 200", pinned.GetProperty("scrollY").GetDouble());
            var held = await MeasureAsync("held");
            Assert.InRange(held.GetProperty("top").GetDouble(), -2, 2);
            await front.Mouse.WheelAsync(0, (float)(held.GetProperty("parentBottom").GetDouble() - held.GetProperty("height").GetDouble() + 100));
            await front.WaitForFunctionAsync("() => document.querySelector('#position-target').getBoundingClientRect().top < -50");
            var released = await MeasureAsync("released");
            Assert.InRange(Math.Abs(released.GetProperty("bottom").GetDouble() - released.GetProperty("parentBottom").GetDouble()), 0, 3);
            await CaptureViewportAsync(front, artifacts, "visitor-released.png");
            await File.WriteAllTextAsync(Path.Combine(directory, "metrics.json"), JsonSerializer.Serialize(measurements), TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(directory, "success.log"), $"{TimeProvider.System.GetUtcNow():O} Chromium {front.Context.Browser!.Version}：普通/缩小位置控件、勾选与重置、保存重开、匿名访客长文滚轮置顶和父容器边缘释放通过。", TestContext.Current.CancellationToken);
        }
        catch
        {
            await CaptureViewportAsync(page, artifacts, "failure.png");
            throw;
        }
    }

    private static async Task<IPage> OpenEditorAsync(AdminSession session)
    {
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        await OpenBlockEditorAsync(page);
        await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
        return page;
    }

    /// <summary>从顶栏的插入器搜一个区块并插进去（当前区块后面；当前是空段落就替换掉），插完关掉面板把焦点还给画布。</summary>
    private static async Task InsertAsync(IPage page, string name)
    {
        await page.ClickAsync(".npe-header__inserter-toggle");
        var panel = page.Locator(".npe-ins");
        await ExpectVisibleAsync(panel);
        await Assertions.Expect(panel.Locator(".npe-ins-search__input")).ToBeFocusedAsync();
        // 搜索框是受控输入：一次填进去（同输入法一次上字），别一个字一个字敲
        await panel.Locator(".npe-ins-search__input").FillAsync(name);
        await panel.Locator(".npe-ins-item", new LocatorLocatorOptions { HasText = name }).First.ClickAsync();
        await panel.Locator("button[aria-label='关闭区块插入器']").ClickAsync();
        await Assertions.Expect(panel).ToHaveCountAsync(0);
        // 原生关闭行为回到顶部触发按钮；继续编辑时显式聚焦正文，保留刚插入的选区。
        await Assertions.Expect(page.Locator(".npe-header__inserter-toggle")).ToBeFocusedAsync();
        var document = page.Locator(".npe-doc[contenteditable=true]");
        await document.FocusAsync();
        await Assertions.Expect(document).ToBeFocusedAsync();
    }

    /// <summary>区块工具栏左边的「区块类型」按钮：可变换时是切换器，不可变换时是静态图标。</summary>
    private static ILocator Switcher(IPage page) =>
        page.Locator(".npe-wbt__switcher button, button.npe-wbt__switcher-static");

    /// <summary>输入后用两次真实鼠标移动恢复浮动栏，不改变文字或单元格选区。</summary>
    private static async Task RevealToolbarAsync(ILocator block)
    {
        // 胶囊按钮的左上角位于圆角裁切之外，从内容内部移动鼠标。
        await block.HoverAsync();
        var bounds = await block.BoundingBoxAsync();
        Assert.NotNull(bounds);
        await block.HoverAsync(new() { Position = new() { X = bounds.Width / 2 + 1, Y = bounds.Height / 2 } });
    }

    private static FilePayload Png(string name, (byte R, byte G, byte B) color) =>
        new() { Name = name, MimeType = "image/png", Buffer = TestImage.Png(320, 200, color) };

    /// <summary>从插入器写入 Markdown 源码，保存重开后逐字保留，并在草稿预览中安全渲染语义。</summary>
    [Fact]
    public async Task Markdown源码保存重开保留空行与实体_草稿预览渲染语义并阻止脚本链接()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);
        await FillTitleAsync(page, "E2E Markdown " + Guid.NewGuid().ToString("N")[..6]);
        await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
        await InsertAsync(page, "Markdown");

        const string source = """
            ## 源码标题

            *强调*与**加粗**，保留 <tag> 和 &amp;。

            [安全链接](https://example.com/markdown)

            [危险链接](javascript:alert%281%29)

            <script>alert('markdown-e2e')</script>
            """;
        var markdown = page.Locator(".npe-doc pre[data-np-markdown]");
        var code = markdown.Locator(":scope > code");
        await ExpectVisibleAsync(markdown);
        await Assertions.Expect(code).ToHaveCountAsync(1);
        // 使用浏览器剪贴板与原生粘贴键，确保空行和 Markdown 标记经过真实作者输入路径。
        await session.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = Host.BaseUrl });
        await page.EvaluateAsync("text => navigator.clipboard.writeText(text)", source);
        await markdown.ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+KeyV");
        // 系统剪贴板可能转换换行格式；先验证输入完整，再以实际粘贴值检查持久化的逐字往返。
        await Assertions.Expect(code).ToHaveTextAsync(new Regex("^" + Regex.Escape(source.ReplaceLineEndings("\n")).Replace("\\n", "\\r?\\n", StringComparison.Ordinal) + "$"));
        var pastedSource = await code.TextContentAsync();
        Assert.NotNull(pastedSource);
        Assert.Equal(source.ReplaceLineEndings("\n"), pastedSource.ReplaceLineEndings("\n"));
        await Assertions.Expect(code.Locator("h2, em, strong, tag, script")).ToHaveCountAsync(0);

        await SaveDraftAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(code).ToHaveTextAsync(new Regex("^" + Regex.Escape(pastedSource) + "$"));
        Assert.Equal(pastedSource, await code.TextContentAsync());

        var preview = await page.RunAndWaitForPopupAsync(async () =>
        {
            await page.ClickAsync(".npe-preview-dropdown button");
            await page.Locator("[role=menu] [role^=menuitem]", new PageLocatorOptions { HasText = "在新标签页中预览" }).ClickAsync();
        });
        preview.SetDefaultTimeout(Timeout);
        var rendered = preview.Locator("main .np-markdown");
        await Assertions.Expect(rendered).ToHaveCountAsync(1);
        await Assertions.Expect(rendered.Locator("h2")).ToHaveTextAsync("源码标题");
        await Assertions.Expect(rendered.Locator("em")).ToHaveTextAsync("强调");
        await Assertions.Expect(rendered.Locator("strong")).ToHaveTextAsync("加粗");
        await Assertions.Expect(rendered.Locator("a[href='https://example.com/markdown']")).ToHaveTextAsync("安全链接");
        await Assertions.Expect(rendered).ToContainTextAsync("保留 <tag> 和 &。");
        await Assertions.Expect(rendered).ToContainTextAsync("<script>alert('markdown-e2e')</script>");
        await Assertions.Expect(rendered.Locator("script, tag, [onclick], a[href^='javascript:' i]")).ToHaveCountAsync(0);
        await preview.CloseAsync();
        await CheckSectionOverviewAsync(page);
    }

    [Fact]
    public async Task 排出落地页并在前台渲染正确_嵌入填地址出预览图库上传出格子()
    {
        Ready();
        var title = "E2E 落地页 " + Guid.NewGuid().ToString("N")[..6];
        await using var session = await SignInAsync();
        session.Page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();
        var page = await OpenEditorAsync(session);
        await FillTitleAsync(page, title);
        await page.Locator(".npe-doc[contenteditable=true]").ClickAsync();
        await page.Keyboard.TypeAsync("开头一段");

        // 区块自己的那段控件：挂在区块工具栏的 .npe-wbt__slot 里
        var slot = page.Locator(".npe-wbt__slot");

        // —— 步骤：图片：空态 → 上传 → 正常态（媒体库地址）→ 说明就地编辑 → 回车到后面的新段落 ——
        await InsertAsync(page, "图片");
        var image = page.Locator("figure.npe-image");
        await Assertions.Expect(image).ToHaveAttributeAsync("data-state", "empty");
        await Assertions.Expect(image.GetByRole(AriaRole.Button, new() { Name = "媒体库", Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(image.GetByRole(AriaRole.Button, new() { Name = "从 URL 插入", Exact = true })).ToBeVisibleAsync();
        var imageUpload = await page.RunAndWaitForFileChooserAsync(() => image.GetByRole(AriaRole.Button, new() { Name = "上传", Exact = true }).ClickAsync());
        await imageUpload.SetFilesAsync(Png("hero.png", (40, 80, 120)));
        await Assertions.Expect(image).ToHaveAttributeAsync("data-state", "ready");
        // 空说明里 ProseMirror 会放一个 img.ProseMirror-separator，只看外壳里的那张图
        await Assertions.Expect(image.Locator(".npe-image__body img")).ToHaveAttributeAsync("src", new Regex("^/media/"));
        var imageCaption = image.Locator("figcaption");
        await Assertions.Expect(imageCaption).ToBeHiddenAsync();
        await SaveDraftAsync(page);
        await image.Locator(".npe-image__body img").ClickAsync();
        var addCaption = slot.GetByRole(AriaRole.Button, new() { Name = "添加说明文字", Exact = true });
        var removeCaption = slot.GetByRole(AriaRole.Button, new() { Name = "移除说明文字", Exact = true });
        await addCaption.ClickAsync();
        await Assertions.Expect(imageCaption).ToBeVisibleAsync();
        await Assertions.Expect(removeCaption).ToHaveAttributeAsync("aria-pressed", "true");
        await Assertions.Expect(page.Locator(".npe-saved-state.is-saved")).ToHaveTextAsync("已保存");
        // 空说明只随编辑选区出现；换块隐藏，重新添加不会产生正文变更。
        var overviewToggle = page.Locator(".npe-header__overview-toggle");
        var overviewWasOpen = await overviewToggle.GetAttributeAsync("aria-expanded") == "true";
        if (!overviewWasOpen)
            await overviewToggle.ClickAsync();
        await SelectTopLevelBlockAsync(page, 0);
        await Assertions.Expect(page.Locator(".npe-doc > p").First).ToHaveClassAsync(new Regex("\\bnpe-selected\\b"));
        await Assertions.Expect(imageCaption).ToBeHiddenAsync();
        if (!overviewWasOpen)
            await overviewToggle.ClickAsync();
        await image.Locator(".npe-image__body img").ClickAsync();
        await addCaption.ClickAsync();
        await page.Keyboard.TypeAsync("封面说明");
        await Assertions.Expect(imageCaption).ToHaveTextAsync("封面说明");
        await image.Locator(".npe-image__body img").ClickAsync();
        await removeCaption.ClickAsync();
        await Assertions.Expect(imageCaption).ToBeHiddenAsync();
        await Assertions.Expect(addCaption).ToHaveAttributeAsync("aria-pressed", "false");
        await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();
        await Assertions.Expect(imageCaption).ToBeVisibleAsync();
        await Assertions.Expect(imageCaption).ToHaveTextAsync("封面说明");
        await imageCaption.ClickAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.TypeAsync("图下一段");

        // —— 步骤：三栏：先从画布选择两栏，用工具栏改成三栏，再从第一栏的追加器插入段落 ——
        await InsertAsync(page, "栏目");
        await page.Locator(".npe-structure-setup.is-columns").GetByRole(AriaRole.Button, new() { Name = "两栏均分", Exact = true }).ClickAsync();
        var columns = page.Locator(".npe-doc > .npe-columns");
        await Assertions.Expect(columns.Locator(":scope > .npe-column")).ToHaveCountAsync(2);
        await RevealToolbarAsync(columns);
        await Assertions.Expect(Switcher(page)).ToHaveAttributeAsync("aria-label", new Regex("^栏目"));
        await slot.Locator("button[aria-label^=布局]").ClickAsync();
        await page.Locator("[role=menu] [role^=menuitem]", new PageLocatorOptions { HasText = "三栏均分" }).ClickAsync();
        await Assertions.Expect(columns.Locator(":scope > .npe-column")).ToHaveCountAsync(3);
        await columns.Locator(".npe-column").First.GetByRole(AriaRole.Button, new() { Name = "添加区块", Exact = true }).ClickAsync();
        await page.Locator(".npe-quick").GetByRole(AriaRole.Option, new() { Name = "段落", Exact = true }).First.ClickAsync();
        await page.Keyboard.TypeAsync("左栏");
        await page.Keyboard.PressAsync("Escape");

        // —— 步骤：表格：2 × 2 起步，Tab 走格，最后一格再 Tab 加一行；「表格」菜单设表头 ——
        await InsertAsync(page, "表格");
        await page.Locator(".npe-structure-setup.is-table").GetByRole(AriaRole.Button, new() { Name = "创建表格", Exact = true }).ClickAsync();
        var table = page.Locator("table.npe-table");
        await Assertions.Expect(table.Locator("tr")).ToHaveCountAsync(2);
        foreach (var cell in new[] { "名", "值", "甲", "1" })
        {
            await page.Keyboard.TypeAsync(cell);
            await page.Keyboard.PressAsync("Tab");
        }

        await Assertions.Expect(table.Locator("tr")).ToHaveCountAsync(3);
        await RevealToolbarAsync(table);
        await slot.GetByRole(AriaRole.Button, new() { Name = "编辑表格", Exact = true }).ClickAsync();
        await page.Locator("[role=menu] [role^=menuitem]", new PageLocatorOptions { HasText = "第一行是表头" }).ClickAsync();
        await Assertions.Expect(table).ToHaveAttributeAsync("data-header", "");
        // 选择第二列的正文格，整列（含表头）右对齐，第一列继续继承默认方向。
        await table.Locator("tr").Nth(1).Locator("td").Nth(1).ClickAsync();
        await slot.GetByRole(AriaRole.Button, new() { Name = "更改列对齐方式", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new() { Name = "列右对齐", Exact = true }).ClickAsync();
        var headerCell = table.Locator("tbody > tr:first-child > th:nth-child(2)");
        var alignedBodyCells = table.Locator("tbody > tr > td:nth-child(2).has-text-align-right");
        var alignedFirstColumn = table.Locator("tr > :first-child[class*='has-text-align-']");
        await Assertions.Expect(headerCell).ToHaveClassAsync("has-text-align-right");
        await Assertions.Expect(headerCell).ToHaveCSSAsync("text-align", "right");
        await Assertions.Expect(alignedBodyCells).ToHaveCountAsync(2);
        await Assertions.Expect(alignedFirstColumn).ToHaveCountAsync(0);

        await page.Keyboard.PressAsync("Escape");

        // —— 步骤：按钮：文字 + 链接浮层（回车应用）；再加一条分隔符 ——
        await InsertAsync(page, "多个按钮");
        await page.Keyboard.TypeAsync("看全部照片");
        await RevealToolbarAsync(page.Locator(".npe-doc .npe-button"));
        await Assertions.Expect(Switcher(page)).ToHaveAttributeAsync("aria-label", new Regex("^按钮"));
        await slot.Locator("button[aria-label^=链接]").ClickAsync();
        var popover = page.Locator(".npe-wlink[role=dialog]");
        await Assertions.Expect(popover.Locator(".npe-wlink__input")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("https://example.com/photos");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(popover.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", "https://example.com/photos");
        await Assertions.Expect(popover.GetByRole(AriaRole.Link)).ToBeFocusedAsync();
        // 「多个按钮」区块只接受按钮：先从面包屑回到顶层的「多个按钮」，分隔符才插得进去
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(popover).ToBeVisibleAsync();
        await page.Locator(".npe-breadcrumb__button", new PageLocatorOptions { HasText = "多个按钮" }).ClickAsync();
        await Assertions.Expect(popover).ToHaveCountAsync(0);
        await InsertAsync(page, "分隔符");

        // —— 步骤：发布 → 前台：核心区块按基础样式渲染 ——
        await PublishAsync(page);
        var permalink = await PermalinkAsync(page, ContentIdOf(page.Url));
        using (var body = JsonDocument.Parse(await FetchBodyAsync(page, ContentIdOf(page.Url))))
        {
            var savedTable = Descendants(body.RootElement.GetProperty("blocks"))
                .Single(block => block.GetProperty("type").GetString() == "core/table");
            var rows = savedTable.GetProperty("attrs").GetProperty("rows").EnumerateArray().ToArray();
            Assert.Equal(3, rows.Length);
            foreach (var row in rows)
            {
                var alignments = row.GetProperty("alignments").EnumerateArray().ToArray();
                Assert.Equal(2, alignments.Length);
                Assert.Equal(JsonValueKind.Null, alignments[0].ValueKind);
                Assert.Equal("right", alignments[1].GetString());
            }
        }

        var front = await page.Context.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        await front.GotoAsync(permalink);
        await Assertions.Expect(front.Locator("h1").First).ToContainTextAsync(title);
        var main = front.Locator("main");
        await Assertions.Expect(main.Locator("figure.np-image img")).ToHaveAttributeAsync("src", new Regex("^/media/"));
        await Assertions.Expect(main.Locator("figure.np-image figcaption")).ToHaveTextAsync("封面说明");
        var cols = main.Locator(".np-columns > .np-column");
        await Assertions.Expect(cols).ToHaveCountAsync(3);
        await Assertions.Expect(cols.First).ToHaveAttributeAsync("style", new Regex("flex-basis:33\\.33%"));
        await Assertions.Expect(cols.First).ToContainTextAsync("左栏");
        Assert.Equal("flex", await main.Locator(".np-columns").EvaluateAsync<string>("el => getComputedStyle(el).display"));
        await Assertions.Expect(main.Locator("table.np-table th")).ToHaveCountAsync(2);
        await Assertions.Expect(main.Locator("table.np-table tbody tr")).ToHaveCountAsync(2);
        await Assertions.Expect(main.Locator("table.np-table thead th:nth-child(2)"))
            .ToHaveClassAsync("has-text-align-right");
        await Assertions.Expect(main.Locator("table.np-table tbody td:nth-child(2).has-text-align-right")).ToHaveCountAsync(2);
        await Assertions.Expect(main.Locator("table.np-table thead th:nth-child(2)")).ToHaveCSSAsync("text-align", "right");
        await Assertions.Expect(main.Locator("table.np-table tbody td:nth-child(2)").First).ToHaveCSSAsync("text-align", "right");
        await Assertions.Expect(main.Locator("table.np-table tr > :first-child[class*='has-text-align-']")).ToHaveCountAsync(0);
        await Assertions.Expect(main.Locator(".np-buttons a.np-button")).ToHaveAttributeAsync("href", "https://example.com/photos");
        await Assertions.Expect(main.Locator(".np-buttons a.np-button")).ToHaveTextAsync("看全部照片");
        await Assertions.Expect(main.Locator("hr")).ToHaveCountAsync(1);
        await front.CloseAsync();
        await page.ReloadAsync();
        await Assertions.Expect(table).ToHaveAttributeAsync("data-header", "");
        await Assertions.Expect(headerCell).ToHaveClassAsync("has-text-align-right");
        await Assertions.Expect(alignedBodyCells).ToHaveCountAsync(2);
        await Assertions.Expect(alignedFirstColumn).ToHaveCountAsync(0);

        // 同一张已发布图片：装饰开关清除可访问文案，撤销恢复，保存后的前台保持相同语义。
        await CheckDecorativeImageAsync(page, permalink);
        await CheckImageCropAsync(page);
        await CheckAttachedImagesAsync(page);
        await CheckOpenverseAsync(page);
        await CheckImageCoverAsync(page, permalink);

        // —— 步骤：新开一篇；嵌入：地址表单 → 回车 → 服务端按白名单解析 → 来源与预览 ——
        page = await OpenEditorAsync(session);

        await InsertAsync(page, "嵌入");
        var embed = page.Locator("figure.npe-embed");
        await Assertions.Expect(embed).ToHaveAttributeAsync("data-state", "empty");
        await embed.Locator("input[aria-label=嵌入URL]").ClickAsync();
        await page.Keyboard.TypeAsync("https://www.bilibili.com/video/BV1xx411c7mD");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(embed).ToHaveAttributeAsync("data-state", "ready");
        await Assertions.Expect(embed).ToHaveAttributeAsync("data-provider", "bilibili");
        const string playerUrl = "https://player.bilibili.com/player.html?bvid=BV1xx411c7mD&autoplay=0";
        await Assertions.Expect(embed.Locator("iframe")).ToHaveAttributeAsync("src", playerUrl);

        // —— 步骤：不支持的地址留在表单里并提示 ——
        await InsertAsync(page, "嵌入");
        var second = page.Locator("figure.npe-embed").Nth(1);
        await second.Locator("input[aria-label=嵌入URL]").ClickAsync();
        await page.Keyboard.TypeAsync("https://example.com/not-a-video");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(second).ToContainTextAsync("抱歉，此内容不能被嵌入。");
        await Assertions.Expect(second.Locator("input[aria-label=嵌入URL]")).ToHaveValueAsync("https://example.com/not-a-video");
        await page.Keyboard.PressAsync("Escape");

        // —— 步骤：图库：空态 → 一次上传两张 → 两个格子；发布后前台是网格里的两张图 ——
        await InsertAsync(page, "图库");
        var gallery = page.Locator("figure.npe-gallery");
        await Assertions.Expect(gallery).ToHaveAttributeAsync("data-state", "empty");
        await gallery.Locator("input[type=file]").SetInputFilesAsync([Png("a.png", (200, 120, 60)), Png("b.png", (60, 120, 200))]);
        await Assertions.Expect(gallery.Locator(".npe-gallery__item img")).ToHaveCountAsync(2, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
        await Assertions.Expect(gallery).ToHaveAttributeAsync("data-state", "ready");

        await FillTitleAsync(page, "E2E 嵌入与图库 " + Guid.NewGuid().ToString("N")[..6]);
        await PublishAsync(page);
        var galleryLink = await PermalinkAsync(page, ContentIdOf(page.Url));
        front = await page.Context.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        await front.GotoAsync(galleryLink);
        main = front.Locator("main");
        await Assertions.Expect(main.Locator("figure.np-embed iframe")).ToHaveAttributeAsync("src", playerUrl);
        await Assertions.Expect(main.Locator("figure.np-gallery img")).ToHaveCountAsync(2);
        Assert.Equal("flex", await main.Locator("figure.np-gallery").EvaluateAsync<string>("el => getComputedStyle(el).display"));
    }

    [Fact]
    public async Task 表格矩形选区可合并跨行列_保存重载后拆分且文字保留()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = await OpenEditorAsync(session);
        await FillTitleAsync(page, "E2E 表格合并 " + Guid.NewGuid().ToString("N")[..6]);
        await InsertAsync(page, "表格");
        await page.Locator(".npe-structure-setup.is-table").GetByRole(AriaRole.Button, new() { Name = "创建表格", Exact = true }).ClickAsync();
        var table = page.Locator("table.npe-table");
        foreach (var text in new[] { "左上", "右上", "左下" })
        {
            await page.Keyboard.TypeAsync(text);
            await page.Keyboard.PressAsync("Tab");
        }

        await page.Keyboard.TypeAsync("右下");
        var tableMenu = page.Locator(".npe-wbt__slot").GetByRole(AriaRole.Button, new() { Name = "编辑表格", Exact = true });
        var merge = page.GetByRole(AriaRole.Menuitem, new() { Name = "合并单元格", Exact = true });
        var split = page.GetByRole(AriaRole.Menuitem, new() { Name = "拆分单元格", Exact = true });
        await RevealToolbarAsync(table);
        await tableMenu.ClickAsync();
        await Assertions.Expect(merge).ToBeDisabledAsync();
        await Assertions.Expect(split).ToBeDisabledAsync();
        await page.Keyboard.PressAsync("Escape");

        // 鼠标 Shift 点另一格建立矩形选区；工具栏保持可用。
        await table.Locator("td").First.ClickAsync();
        await table.Locator("td").Last.ClickAsync(new LocatorClickOptions { Modifiers = [KeyboardModifier.Shift] });
        await tableMenu.ClickAsync();
        await Assertions.Expect(merge).ToBeEnabledAsync();
        await page.Keyboard.PressAsync("Escape");

        // 从文字末尾用 Shift + 方向键扩展到右下格，覆盖两行两列。
        await table.Locator("td").First.ClickAsync();
        await MoveEditorCaretAsync(page, "End");
        await page.Keyboard.PressAsync("Shift+ArrowRight");
        await page.Keyboard.PressAsync("Shift+ArrowDown");
        await tableMenu.ClickAsync();
        await Assertions.Expect(merge).ToBeEnabledAsync();
        await merge.ClickAsync();
        var merged = table.Locator("td[colspan='2'][rowspan='2']");
        await Assertions.Expect(merged).ToHaveCountAsync(1);
        foreach (var text in new[] { "左上", "右上", "左下", "右下" })
        {
            await Assertions.Expect(merged).ToContainTextAsync(text);
        }

        await SaveDraftAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(merged).ToHaveCountAsync(1);
        var preview = await page.Context.NewPageAsync();
        await preview.GotoAsync($"/_np/preview/{ContentIdOf(page.Url)}");
        var frontMerged = preview.Locator("table.np-table td[colspan='2'][rowspan='2']");
        await Assertions.Expect(frontMerged).ToHaveCountAsync(1);
        foreach (var text in new[] { "左上", "右上", "左下", "右下" })
        {
            await Assertions.Expect(frontMerged).ToContainTextAsync(text);
        }

        await preview.CloseAsync();
        foreach (var text in new[] { "左上", "右上", "左下", "右下" })
        {
            await Assertions.Expect(merged).ToContainTextAsync(text);
        }

        await merged.ClickAsync();
        await tableMenu.ClickAsync();
        await Assertions.Expect(merge).ToBeDisabledAsync();
        await Assertions.Expect(split).ToBeEnabledAsync();
        await split.ClickAsync();
        await Assertions.Expect(table.Locator("tr")).ToHaveCountAsync(2);
        await Assertions.Expect(table.Locator("td")).ToHaveCountAsync(4);
        await Assertions.Expect(merged).ToHaveCountAsync(0);
        foreach (var text in new[] { "左上", "右上", "左下", "右下" })
        {
            await Assertions.Expect(table).ToContainTextAsync(text);
        }

        await SaveDraftAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(table.Locator("td")).ToHaveCountAsync(4);
        await Assertions.Expect(merged).ToHaveCountAsync(0);
    }

    /// <summary>在同一篇已保存文章中检索 Openverse，验证真实上传、失败边界、署名及保存重开。</summary>
    private static async Task CheckOpenverseAsync(IPage page)
    {
        const string localId = "12345678-1234-4234-8234-123456789abc";
        const string externalId = "87654321-4321-4321-8321-cba987654321";
        const string localUrl = "https://images.example.org/netpress-openverse/local.png";
        const string externalUrl = "https://images.example.org/netpress-openverse/external.png";
        var searchCount = 0;
        var queries = new List<string>();
        var invalidUpload = true;
        var png = TestImage.Png(320, 200, (90, 150, 80));
        var originalCount = await page.Locator("figure.npe-image").CountAsync();
        var contentId = ContentIdOf(page.Url);
        await page.RouteAsync("https://api.openverse.org/v1/images/**", async route =>
        {
            var uri = new Uri(route.Request.Url);
            queries.Add(uri.Query);
            Assert.Contains("page_size=20", uri.Query, StringComparison.Ordinal);
            Assert.Contains("license=pdm%2Ccc0", uri.Query, StringComparison.Ordinal);
            await route.FulfillAsync(new()
            {
                Status = ++searchCount == 1 ? 503 : 200,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new
                {
                    results = new[]
                    {
                        new { id = localId, title = "本地花园 &amp; 光", url = localUrl, thumbnail = localUrl + "?thumbnail", creator = "园丁 <script>作者</script>", creator_url = "https://example.org/author", foreign_landing_url = "https://example.org/work", license = "cc0", license_version = "1.0", license_url = "https://creativecommons.org/publicdomain/zero/1.0/", mature = false },
                        new { id = externalId, title = "外部花园", url = externalUrl, thumbnail = localUrl + "?thumbnail", creator = "外部作者", creator_url = "javascript:alert(1)", foreign_landing_url = "https://example.org/external", license = "pdm", license_version = "1.0", license_url = "https://creativecommons.org/publicdomain/mark/1.0/", mature = false }
                    }
                })
            });
        });
        await page.RouteAsync("https://images.example.org/netpress-openverse/**", async route =>
        {
            await route.FulfillAsync(new()
            {
                Status = route.Request.Url == externalUrl ? 503 : 200,
                ContentType = "image/png",
                // 仅外部下载使用替身；不可识别的真实文件交由本机上传 API 拒绝。
                BodyBytes = invalidUpload && route.Request.Url == localUrl ? new byte[] { 1, 2, 3 } : png
            });
        });
        await page.Locator(".npe-header__inserter-toggle").ClickAsync();
        var panel = page.Locator(".npe-ins");
        await panel.GetByRole(AriaRole.Tab, new() { Name = "媒体", Exact = true }).ClickAsync();
        await panel.GetByRole(AriaRole.Tab, new() { Name = "Openverse", Exact = true }).ClickAsync();
        var source = panel.Locator(".npe-ins-openverse");
        await Assertions.Expect(source.GetByRole(AriaRole.Alert)).ToContainTextAsync("未能获取 Openverse 图片。");
        await source.GetByRole(AriaRole.Button, new() { Name = "重试", Exact = true }).ClickAsync();
        await Assertions.Expect(source.GetByRole(AriaRole.Option)).ToHaveCountAsync(2);
        var searched = page.WaitForResponseAsync(response => response.Url.StartsWith("https://api.openverse.org/v1/images/", StringComparison.Ordinal) && response.Url.Contains("q=%E8%8A%B1%E5%9B%AD", StringComparison.Ordinal));
        await source.GetByRole(AriaRole.Searchbox, new() { Name = "搜索 Openverse", Exact = true }).FillAsync("花园");
        Assert.Equal(200, (await searched).Status);
        await Assertions.Expect(source.GetByRole(AriaRole.Option)).ToHaveCountAsync(2);
        Assert.Contains(queries, query => query.Contains("q=%E8%8A%B1%E5%9B%AD", StringComparison.Ordinal));
        await CaptureViewportAsync(page, "openverse-netpress", "openverse-list.png");

        var local = source.GetByRole(AriaRole.Option, new() { Name = "本地花园 & 光", Exact = true });
        await local.HoverAsync();
        await source.Locator(".npe-ins-media__options button").First.ClickAsync();
        var report = page.GetByRole(AriaRole.Menuitem, new() { Name = "报告 image 相关问题", Exact = true });
        await Assertions.Expect(report).ToHaveAttributeAsync("href", $"https://wordpress.org/openverse/image/{localId}/report/");
        await Assertions.Expect(report).ToHaveAttributeAsync("target", "_blank");
        // 捕获真实菜单点击的外链目标，避免浏览器实际访问报告站。
        await report.EvaluateAsync("element => element.addEventListener('click', event => { event.preventDefault(); document.documentElement.dataset.openverseReport = element.href; }, { once: true })");
        await report.ClickAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-openverse-report", $"https://wordpress.org/openverse/image/{localId}/report/");

        var failedUpload = page.WaitForResponseAsync(response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath == "/api/v1/media");
        await local.ClickAsync();
        Assert.Equal(422, (await failedUpload).Status);
        await Assertions.Expect(source.GetByRole(AriaRole.Alert)).ToContainTextAsync("无法识别的文件类型");
        await Assertions.Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "插入外部图片", Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("figure.npe-image")).ToHaveCountAsync(originalCount);

        invalidUpload = false;
        var upload = page.WaitForResponseAsync(response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath == "/api/v1/media");
        await local.ClickAsync();
        var uploadedResponse = await upload;
        Assert.Equal(201, uploadedResponse.Status);
        using var uploaded = JsonDocument.Parse(await uploadedResponse.TextAsync());
        var mediaId = uploaded.RootElement.GetProperty("id").GetInt64();
        var mediaUrl = uploaded.RootElement.GetProperty("url").GetString()!;
        Assert.StartsWith("/media/", mediaUrl, StringComparison.Ordinal);
        var actualFile = await page.APIRequest.GetAsync(mediaUrl);
        Assert.Equal(200, actualFile.Status);
        Assert.Equal(png, await actualFile.BodyAsync());
        var mediaResponse = await page.APIRequest.GetAsync($"/api/v1/media/{mediaId}");
        Assert.Equal(200, mediaResponse.Status);
        using var media = JsonDocument.Parse(await mediaResponse.TextAsync());
        Assert.Equal(contentId, media.RootElement.GetProperty("attachedTo").GetInt64());
        var localFigure = page.Locator("figure.npe-image").Filter(new() { Has = page.Locator($".npe-image__body img[src='{mediaUrl}']") });
        await Assertions.Expect(localFigure).ToHaveCountAsync(1);
        await Assertions.Expect(localFigure.Locator("figcaption")).ToContainTextAsync("园丁 <script>作者</script>");
        await Assertions.Expect(localFigure.Locator("figcaption script, figcaption a[href^='javascript:' i]")).ToHaveCountAsync(0);
        await Assertions.Expect(localFigure.Locator("figcaption a")).ToHaveCountAsync(3);
        await Assertions.Expect(localFigure.Locator("figcaption a[href='https://example.org/work']")).ToHaveCountAsync(1);
        await Assertions.Expect(localFigure.Locator("figcaption a[href='https://creativecommons.org/publicdomain/zero/1.0/?ref=openverse']")).ToHaveCountAsync(1);
        foreach (var link in await localFigure.Locator("figcaption a").AllAsync())
        {
            await Assertions.Expect(link).ToHaveAttributeAsync("target", "_blank");
            await Assertions.Expect(link).ToHaveAttributeAsync("rel", new Regex("noopener"));
        }

        // 插入后面板保持开启；下载失败的取消不产生内容，再次确认才允许外链。
        var external = source.GetByRole(AriaRole.Option, new() { Name = "外部花园", Exact = true });
        var confirm = page.GetByRole(AriaRole.Dialog, new() { Name = "插入外部图片", Exact = true });
        await external.ClickAsync();
        await Assertions.Expect(confirm).ToBeVisibleAsync();
        await CaptureViewportAsync(page, "openverse-netpress", "openverse-external-confirm.png");
        await confirm.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("figure.npe-image")).ToHaveCountAsync(originalCount + 1);
        await external.ClickAsync();
        await confirm.GetByRole(AriaRole.Button, new() { Name = "插入", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator($".npe-image__body img[src='{externalUrl}']")).ToHaveCountAsync(1);
        await panel.GetByRole(AriaRole.Button, new() { Name = "关闭区块插入器" }).ClickAsync();
        await UpdateAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(localFigure).ToHaveCountAsync(1);
        await Assertions.Expect(localFigure.Locator("figcaption")).ToContainTextAsync("园丁 <script>作者</script>");
        await Assertions.Expect(page.Locator($".npe-image__body img[src='{externalUrl}']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".npe-doc figcaption script, .npe-doc figcaption a[href^='javascript:' i]")).ToHaveCountAsync(0);
        using var saved = JsonDocument.Parse(await FetchBodyAsync(page, contentId));
        var imageAttrs = Descendants(saved.RootElement.GetProperty("blocks")).Where(block => block.GetProperty("type").GetString() == "core/image").Select(block => block.GetProperty("attrs")).ToList();
        Assert.Contains(imageAttrs, attrs => attrs.TryGetProperty("media", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt64() == mediaId);
        Assert.Contains(imageAttrs, attrs => attrs.GetProperty("src").GetString() == externalUrl && (!attrs.TryGetProperty("media", out var id) || id.ValueKind == JsonValueKind.Null));
        var directory = Path.Combine(RepoPaths.Artifacts, "openverse-netpress");
        Directory.CreateDirectory(directory);
        await File.AppendAllTextAsync(Path.Combine(directory, "success.log"), $"{TimeProvider.System.GetUtcNow():O} Openverse Chromium：检索重试、搜索、报告链接、真实上传拒绝及成功、附加当前文章、署名、安全链接、外部确认取消/插入、保存重开通过。{Environment.NewLine}");
    }

    /// <summary>在已保存文章上多选附加图片，并从单张图片的菜单取消附加。</summary>
    private static async Task CheckAttachedImagesAsync(IPage page)
    {
        var contentId = ContentIdOf(page.Url);
        var media = new List<JsonElement>();
        for (var i = 0; i < 2; i++)
            media.Add(await UploadEditorImageAsync(page, $"attached-{Guid.NewGuid():N}"));
        await page.Locator(".npe-header__inserter-toggle").ClickAsync();
        var panel = page.Locator(".npe-ins");
        await panel.GetByRole(AriaRole.Tab, new() { Name = "媒体", Exact = true }).ClickAsync();
        await panel.GetByRole(AriaRole.Tab, new() { Name = "附加的图片", Exact = true }).ClickAsync();
        await panel.GetByRole(AriaRole.Button, new() { Name = "附加图片", Exact = true }).ClickAsync();
        var picker = page.Locator("dialog.np-picker");
        foreach (var item in media)
            await picker.GetByRole(AriaRole.Option, new() { Name = item.GetProperty("title").GetString(), Exact = true }).ClickAsync();
        await picker.Locator("button.np-btn--primary").ClickAsync();
        await Assertions.Expect(panel).ToContainTextAsync("已将 2 张图片附加至当前文章。");
        foreach (var item in media)
            await CheckParentAsync(item, contentId);

        var first = panel.Locator($"[data-media-id='{media[0].GetProperty("id").GetInt64()}']");
        var options = first.Locator(".npe-ins-media__options button").First;
        var detach = page.GetByRole(AriaRole.Menuitem, new() { Name = "取消附加图片" });
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "取消附加图片" });
        await options.ClickAsync();
        await detach.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(options).ToBeFocusedAsync();
        await CheckParentAsync(media[0], contentId);
        await options.ClickAsync();
        await detach.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消附加", Exact = true }).ClickAsync();
        await Assertions.Expect(first).ToHaveCountAsync(0);
        await CheckParentAsync(media[0], null);
        await CheckParentAsync(media[1], contentId);
        await panel.GetByRole(AriaRole.Button, new() { Name = "关闭区块插入器" }).ClickAsync();

        async Task CheckParentAsync(JsonElement item, long? expected)
        {
            var response = await page.APIRequest.GetAsync($"/api/v1/media/{item.GetProperty("id").GetInt64()}");
            Assert.Equal(200, response.Status);
            using var document = JsonDocument.Parse(await response.TextAsync());
            var parent = document.RootElement.GetProperty("attachedTo");
            Assert.Equal(expected, parent.ValueKind == JsonValueKind.Null ? (long?)null : parent.GetInt64());
            Assert.Equal(item.GetProperty("url").GetString(), document.RootElement.GetProperty("url").GetString());
        }
    }

    /// <summary>复用落地页图片，验证替换菜单、真实上传、URL、重置撤销及装饰图保存与前台。</summary>
    private static async Task CheckDecorativeImageAsync(IPage page, string permalink)
    {
        var libraryReplacement = await UploadEditorImageAsync(page, $"replacement-library-{Guid.NewGuid():N}");
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 1);
        var image = page.Locator("figure.npe-image");
        const string imageBodySelector = "figure.npe-image .npe-image__body";
        var imageBody = page.Locator(imageBodySelector);
        var img = imageBody.Locator("img");
        var caption = image.Locator("figcaption");
        var settings = page.Locator(".npe-block-tab");
        var decorative = settings.GetByRole(AriaRole.Checkbox, new() { Name = "标记为装饰", Exact = true });
        var alt = settings.GetByRole(AriaRole.Textbox, new() { Name = "替代文本", Exact = true });
        var linkButton = page.Locator(".npe-wbt__slot").GetByRole(AriaRole.Button, new() { Name = "链接", Exact = true });
        var linkDialog = page.GetByRole(AriaRole.Dialog, new() { Name = "图片链接", Exact = true });
        var linkURL = linkDialog.GetByRole(AriaRole.Combobox, new() { Name = "网址", Exact = true });
        var linkPreview = linkDialog.Locator(".npe-image-link__preview a");
        // 图片链接仅经工具栏编辑和核对，不将侧栏隐藏字段当成链接为空。
        async Task ShowImageTabAsync(string name)
        {
            var tab = settings.GetByRole(AriaRole.Tab, new() { Name = name, Exact = true });
            await tab.ClickAsync();
            await Assertions.Expect(tab).ToHaveAttributeAsync("aria-selected", "true");
        }
        async Task SelectImageAsync()
        {
            // Undo 可能重建预览节点。每帧用当前 DOM 取坐标，再通过负责选区的容器点击图片中心。
            var geometry = await page.WaitForFunctionAsync("""
                selector => {
                  const body = document.querySelector(selector);
                  const bitmap = body?.querySelector('img');
                  if (!bitmap) return null;
                  const rect = bitmap.getBoundingClientRect();
                  if (!rect.width || !rect.height) return null;
                  const container = body.getBoundingClientRect();
                  return [rect.left - container.left + rect.width / 2, rect.top - container.top + rect.height / 2];
                }
                """, imageBodySelector);
            var point = await geometry.JsonValueAsync<float[]>();
            await geometry.DisposeAsync();
            await imageBody.ClickAsync(new() { Position = new() { X = point[0], Y = point[1] } });
        }
        async Task OpenImageLinkAsync()
        {
            await SelectImageAsync();
            await linkButton.ClickAsync();
            await Assertions.Expect(linkDialog).ToBeVisibleAsync();
        }
        async Task CloseImageLinkAsync()
        {
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(linkDialog).ToHaveCountAsync(0);
            await ShowImageTabAsync("内容");
        }
        async Task AssertImageLinkAsync(string expected)
        {
            await OpenImageLinkAsync();
            if (expected.Length == 0)
            {
                await Assertions.Expect(linkURL).ToHaveAttributeAsync("aria-label", "网址");
                await Assertions.Expect(linkURL).ToHaveValueAsync("");
                await Assertions.Expect(linkPreview).ToHaveCountAsync(0);
            }
            else
            {
                await Assertions.Expect(linkPreview).ToHaveAttributeAsync("href", expected);
                await Assertions.Expect(linkDialog.GetByRole(AriaRole.Button, new() { Name = "编辑", Exact = true })).ToBeVisibleAsync();
                await Assertions.Expect(linkDialog.GetByRole(AriaRole.Button, new() { Name = "移除链接", Exact = true })).ToBeVisibleAsync();
            }
            await CloseImageLinkAsync();
        }
        async Task SetDecorativeAsync(bool value)
        {
            await ShowImageTabAsync("内容");
            if (await decorative.IsCheckedAsync() != value)
                await settings.GetByText("标记为装饰", new() { Exact = true }).ClickAsync();
            if (value)
                await Assertions.Expect(decorative).ToBeCheckedAsync();
            else
                await Assertions.Expect(decorative).Not.ToBeCheckedAsync();
        }

        // 没有替代文字也不能推断为装饰；先建立可被一次撤销完整恢复的真实文案。
        await Assertions.Expect(decorative).Not.ToBeCheckedAsync();
        await Assertions.Expect(alt).ToHaveValueAsync("");
        await alt.FillAsync("封面替代文字");
        await OpenImageLinkAsync();
        await Assertions.Expect(linkURL).ToHaveAttributeAsync("aria-label", "网址");
        await Assertions.Expect(linkURL).ToHaveValueAsync("");
        await Assertions.Expect(linkPreview).ToHaveCountAsync(0);
        await linkURL.FillAsync("/decorative-target");
        await linkDialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(linkPreview).ToHaveAttributeAsync("href", "/decorative-target");
        await CloseImageLinkAsync();
        await Assertions.Expect(caption).ToHaveTextAsync("封面说明");
        var dialogSeen = false;
        EventHandler<IDialog> recordDialog = (_, _) => dialogSeen = true;
        page.Dialog += recordDialog;
        try
        {
            await SetDecorativeAsync(true);
            await Assertions.Expect(img).ToHaveAttributeAsync("role", "none");
            Assert.False(dialogSeen, "标记装饰应立即生效，不出现确认对话框。");
        }
        finally
        {
            page.Dialog -= recordDialog;
        }

        await Assertions.Expect(decorative).ToBeCheckedAsync();
        await Assertions.Expect(settings.GetByText("对辅助技术隐藏。", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(alt).ToHaveCountAsync(0);
        await Assertions.Expect(caption).ToBeHiddenAsync();
        await Assertions.Expect(img).ToHaveAttributeAsync("alt", "");
        await Assertions.Expect(image.Locator(".npe-image__link")).ToHaveCountAsync(0);
        // 设置栏正在持有焦点时画布浮栏会隐藏，先回到图片区块。
        await SelectImageAsync();
        await Assertions.Expect(page.Locator(".npe-wbt button[aria-label='链接'], .npe-wbt button[aria-label='链接（已设置）']")).ToHaveCountAsync(0);
        var replace = page.Locator(".npe-wbt__slot").GetByRole(AriaRole.Button, new() { Name = "替换", Exact = true });
        await Assertions.Expect(replace).ToBeEnabledAsync();
        await replace.ClickAsync();
        var replacement = page.Locator(".npe-image-replace");
        var picker = page.Locator("dialog.np-picker[open]");
        await Assertions.Expect(picker).ToHaveCountAsync(0);
        await Assertions.Expect(replacement.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", await img.GetAttributeAsync("src") ?? "");
        await Assertions.Expect(replacement.GetByRole(AriaRole.Button, new() { Name = "复制链接", Exact = true })).ToBeVisibleAsync();
        await CaptureViewportAsync(page, "image-replace-netpress", "replace.png");
        await replacement.GetByRole(AriaRole.Menuitem, new() { Name = "打开媒体库", Exact = true }).ClickAsync();
        await Assertions.Expect(picker).ToBeVisibleAsync();
        await picker.Locator(".np-picker__close").ClickAsync();
        await Assertions.Expect(picker).ToHaveCountAsync(0);
        await Assertions.Expect(decorative).ToBeCheckedAsync();
        await Assertions.Expect(img).ToHaveAttributeAsync("role", "none");

        // 实际选择媒体后仍为装饰图；撤销替换后再走浏览器文件选择入口。
        var originalSource = await img.GetAttributeAsync("src") ?? throw new InvalidOperationException("图片缺少地址。");
        await SelectImageAsync();
        await replace.ClickAsync();
        await replacement.GetByRole(AriaRole.Menuitem, new() { Name = "打开媒体库", Exact = true }).ClickAsync();
        await picker.GetByRole(AriaRole.Option, new() { Name = libraryReplacement.GetProperty("title").GetString(), Exact = true }).ClickAsync();
        await picker.Locator("button.np-btn--primary").ClickAsync();
        await Assertions.Expect(picker).ToHaveCountAsync(0);
        await Assertions.Expect(img).ToHaveAttributeAsync("src", libraryReplacement.GetProperty("url").GetString() ?? "");
        await Assertions.Expect(img).ToHaveAttributeAsync("role", "none");
        await Assertions.Expect(img).ToHaveAttributeAsync("alt", "");
        await Assertions.Expect(image.Locator(".npe-image__link")).ToHaveCountAsync(0);
        await UndoEditorAsync(page);
        await Assertions.Expect(img).ToHaveAttributeAsync("src", originalSource);
        await SelectImageAsync();
        await replace.ClickAsync();
        var chooser = await page.RunAndWaitForFileChooserAsync(() => replacement.GetByRole(AriaRole.Menuitem, new() { Name = "上传", Exact = true }).ClickAsync());
        await chooser.SetFilesAsync(Png("replacement.png", (120, 70, 30)));
        await Assertions.Expect(img).Not.ToHaveAttributeAsync("src", originalSource);
        await Assertions.Expect(img).ToHaveAttributeAsync("src", new Regex("^/media/"));
        await Assertions.Expect(img).ToHaveAttributeAsync("role", "none");
        await Assertions.Expect(img).ToHaveAttributeAsync("alt", "");
        await Assertions.Expect(image.Locator(".npe-image__link")).ToHaveCountAsync(0);
        await UndoEditorAsync(page);

        await UndoEditorAsync(page);
        await Assertions.Expect(decorative).Not.ToBeCheckedAsync();
        await Assertions.Expect(alt).ToHaveValueAsync("封面替代文字");
        await AssertImageLinkAsync("/decorative-target");
        await Assertions.Expect(caption).ToBeVisibleAsync();
        await Assertions.Expect(caption).ToHaveTextAsync("封面说明");
        await Assertions.Expect(img).Not.ToHaveAttributeAsync("role", "none");

        // URL 编辑取消不改变图片；应用解除媒体 ID，保留作者文案和说明，保存后可撤销。
        var source = await img.GetAttributeAsync("src") ?? throw new InvalidOperationException("图片缺少地址。");
        await SelectImageAsync();
        await replace.ClickAsync();
        await replacement.GetByRole(AriaRole.Button, new() { Name = "编辑链接", Exact = true }).ClickAsync();
        await replacement.Locator("input[type=text]").FillAsync(source + "?cancelled=1");
        await replacement.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(img).ToHaveAttributeAsync("src", source);
        if (await replacement.CountAsync() == 0)
            await replace.ClickAsync();
        await replacement.GetByRole(AriaRole.Button, new() { Name = "编辑链接", Exact = true }).ClickAsync();
        await replacement.Locator("input[type=text]").FillAsync(source + "?replacement=1");
        await replacement.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(img).ToHaveAttributeAsync("src", source + "?replacement=1");
        await Assertions.Expect(caption).ToHaveTextAsync("封面说明");
        await UpdateAsync(page);
        using (var saved = JsonDocument.Parse(await FetchBodyAsync(page, ContentIdOf(page.Url))))
        {
            var attrs = Descendants(saved.RootElement.GetProperty("blocks")).Single(block => block.GetProperty("type").GetString() == "core/image").GetProperty("attrs");
            Assert.Equal(source + "?replacement=1", attrs.GetProperty("src").GetString());
            Assert.False(attrs.TryGetProperty("media", out _));
            Assert.False(attrs.TryGetProperty("url", out _));
            Assert.Equal("封面说明", attrs.GetProperty("caption").GetString());
        }
        await SelectImageAsync();
        await replace.ClickAsync();
        await replacement.GetByRole(AriaRole.Menuitem, new() { Name = "重置", Exact = true }).ClickAsync();
        await Assertions.Expect(image).ToHaveAttributeAsync("data-state", "empty");
        await UndoEditorAsync(page);
        await Assertions.Expect(img).ToHaveAttributeAsync("src", source + "?replacement=1");
        await Assertions.Expect(caption).ToHaveTextAsync("封面说明");
        await UndoEditorAsync(page);
        await Assertions.Expect(img).ToHaveAttributeAsync("src", source);

        await SetDecorativeAsync(true);
        await SetDecorativeAsync(false);
        await Assertions.Expect(alt).ToHaveValueAsync("");
        await AssertImageLinkAsync("");
        await Assertions.Expect(caption).ToHaveTextAsync("");

        await SetDecorativeAsync(true);
        await UpdateAsync(page);
        await page.ReloadAsync();
        await OpenBlockPanelsAsync(page);
        await SelectTopLevelBlockAsync(page, 1);
        await Assertions.Expect(decorative).ToBeCheckedAsync();
        await Assertions.Expect(img).ToHaveAttributeAsync("role", "none");
        using (var saved = JsonDocument.Parse(await FetchBodyAsync(page, ContentIdOf(page.Url))))
        {
            var attrs = Descendants(saved.RootElement.GetProperty("blocks")).Single(block => block.GetProperty("type").GetString() == "core/image").GetProperty("attrs");
            Assert.True(attrs.GetProperty("isDecorative").GetBoolean());
            foreach (var name in new[] { "alt", "link", "caption" })
                Assert.True(!attrs.TryGetProperty(name, out var value) || value.GetString() == "", $"装饰图不保存 {name} 文案。");
        }

        var front = await page.Context.NewPageAsync();
        front.SetDefaultTimeout(Timeout);
        try
        {
            await front.GotoAsync(permalink);
            var figure = front.Locator("main figure.np-image");
            await Assertions.Expect(figure.Locator("img")).ToHaveAttributeAsync("role", "none");
            await Assertions.Expect(figure.Locator("img")).ToHaveAttributeAsync("alt", "");
            await Assertions.Expect(figure.Locator("a, figcaption")).ToHaveCountAsync(0);

            await SetDecorativeAsync(false);
            await UpdateAsync(page);
            await page.ReloadAsync();
            await OpenBlockPanelsAsync(page);
            await SelectTopLevelBlockAsync(page, 1);
            await Assertions.Expect(decorative).Not.ToBeCheckedAsync();
            await Assertions.Expect(alt).ToHaveValueAsync("");
            await AssertImageLinkAsync("");
            using (var saved = JsonDocument.Parse(await FetchBodyAsync(page, ContentIdOf(page.Url))))
            {
                var attrs = Descendants(saved.RootElement.GetProperty("blocks")).Single(block => block.GetProperty("type").GetString() == "core/image").GetProperty("attrs");
                Assert.False(attrs.TryGetProperty("isDecorative", out _));
            }
            await front.ReloadAsync();
            await Assertions.Expect(figure.Locator("img")).Not.ToHaveAttributeAsync("role", "none");
            await Assertions.Expect(figure.Locator("img")).ToHaveAttributeAsync("alt", "");
            await Assertions.Expect(figure.Locator("a, figcaption")).ToHaveCountAsync(0);
        }
        finally
        {
            await front.CloseAsync();
        }
    }

    /// <summary>复用落地页原图，经真实按钮转封面并验证内部编辑、撤销和发布重开。</summary>
    private static async Task CheckImageCoverAsync(IPage page, string permalink)
    {
        const string artifacts = "image-cover-netpress";
        var directory = Path.Combine(RepoPaths.Artifacts, artifacts);
        Directory.CreateDirectory(directory);
        try
        {
            var contentId = ContentIdOf(page.Url);
            var hero = page.Locator("figure.npe-image").First;
            var slot = page.Locator(".npe-wbt__slot");
            // 装饰图验收清空了说明；在原 hero 上实际编辑并保存，再作为转换基线。
            await hero.Locator(".npe-image__body img").ClickAsync();
            await slot.GetByRole(AriaRole.Button, new() { Name = "添加说明文字", Exact = true }).ClickAsync();
            await page.Keyboard.TypeAsync("封面说明");
            await Assertions.Expect(hero.Locator("figcaption")).ToHaveTextAsync("封面说明");
            await UpdateAsync(page);
            using var before = JsonDocument.Parse(await FetchBodyAsync(page, contentId));
            var original = Descendants(before.RootElement.GetProperty("blocks")).First(block => block.GetProperty("type").GetString() == "core/image");
            var originalAttrs = original.GetProperty("attrs");
            var source = originalAttrs.GetProperty("src").GetString()!;
            var mediaId = originalAttrs.GetProperty("media").GetInt64();
            var heroId = original.GetProperty("id").GetString();
            await hero.Locator(".npe-image__body img").ClickAsync();
            var convert = slot.GetByRole(AriaRole.Button, new() { Name = "在图片上添加文字", Exact = true });
            await Assertions.Expect(convert).ToBeVisibleAsync();
            await Assertions.Expect(convert).ToBeEnabledAsync();
            await CaptureViewportAsync(page, artifacts, "before.png");
            await convert.ClickAsync();
            var cover = page.Locator(".npe-doc .npe-cover");
            var paragraph = cover.Locator(".np-cover__inner > p");
            await Assertions.Expect(cover).ToHaveCountAsync(1);
            await Assertions.Expect(cover).ToHaveClassAsync(new Regex("\\bProseMirror-selectednode\\b"));
            await Assertions.Expect(Switcher(page)).ToHaveAttributeAsync("aria-label", new Regex("^封面"));
            await Assertions.Expect(cover.Locator("img.np-cover__media")).ToHaveAttributeAsync("src", source);
            await Assertions.Expect(paragraph).ToHaveTextAsync("封面说明");
            await Assertions.Expect(paragraph).ToHaveCSSAsync("text-align", "center");
            await Assertions.Expect(cover.Locator(".np-cover__overlay")).ToHaveCSSAsync("opacity", "0.5");
            await CaptureViewportAsync(page, artifacts, "converted.png");
            await UndoEditorAsync(page);
            await Assertions.Expect(cover).ToHaveCountAsync(0);
            await Assertions.Expect(hero.Locator(".npe-image__body img")).ToHaveAttributeAsync("src", source);
            await Assertions.Expect(hero.Locator("figcaption")).ToHaveTextAsync("封面说明");
            await page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "重做", Exact = true }).ClickAsync();
            await Assertions.Expect(cover).ToHaveClassAsync(new Regex("\\bProseMirror-selectednode\\b"));
            await slot.GetByRole(AriaRole.Button, new() { Name = "更改内容位置", Exact = true }).ClickAsync();
            var positions = page.GetByRole(AriaRole.Group, new() { Name = "更改内容位置", Exact = true });
            await Assertions.Expect(positions.GetByRole(AriaRole.Button)).ToHaveCountAsync(9);
            await positions.GetByRole(AriaRole.Button, new() { Name = "bottom right", Exact = true }).ClickAsync();
            await Assertions.Expect(cover).ToHaveClassAsync(new Regex("\\bhas-position-bottom-right\\b"));
            var fullHeight = slot.GetByRole(AriaRole.Button, new() { Name = "全高", Exact = true });
            var initialHeight = await cover.EvaluateAsync<string>("el => el.style.minHeight");
            var initialComputedHeight = await cover.EvaluateAsync<string>("el => getComputedStyle(el).minHeight");
            var canvasHeight = await page.Locator(".npe-app__canvas").EvaluateAsync<string>("el => getComputedStyle(el).height");
            await fullHeight.ClickAsync();
            await Assertions.Expect(fullHeight).ToHaveAttributeAsync("aria-pressed", "true");
            Assert.Equal("calc(100 * var(--npe-cover-viewport-height-unit, 1vh))", await cover.EvaluateAsync<string>("el => el.style.minHeight"));
            await Assertions.Expect(cover).ToHaveCSSAsync("min-height", canvasHeight);
            await fullHeight.ClickAsync();
            await Assertions.Expect(fullHeight).ToHaveAttributeAsync("aria-pressed", "false");
            Assert.Equal(initialHeight, await cover.EvaluateAsync<string>("el => el.style.minHeight"));
            await Assertions.Expect(cover).ToHaveCSSAsync("min-height", initialComputedHeight);
            var textEnd = await paragraph.EvaluateAsync<float[]>("""
                element => {
                  const range = element.ownerDocument.createRange();
                  range.selectNodeContents(element);
                  const text = range.getBoundingClientRect();
                  const box = element.getBoundingClientRect();
                  return [text.right - box.left - 1, text.top - box.top + text.height / 2];
                }
                """);
            await paragraph.ClickAsync(new() { Position = new() { X = textEnd[0], Y = textEnd[1] } });
            Assert.True(await paragraph.EvaluateAsync<bool>("element => element.contains(element.ownerDocument.getSelection().anchorNode)"));
            await page.Keyboard.TypeAsync("：真实封面正文");
            const string text = "封面说明：真实封面正文";
            await Assertions.Expect(paragraph).ToHaveTextAsync(text);
            await UpdateAsync(page);
            await page.ReloadAsync();
            await Assertions.Expect(paragraph).ToHaveTextAsync(text);
            await Assertions.Expect(cover).ToHaveClassAsync(new Regex("\\bhas-position-bottom-right\\b"));
            await Assertions.Expect(cover.Locator("img.np-cover__media")).ToHaveAttributeAsync("src", source);
            using var saved = JsonDocument.Parse(await FetchBodyAsync(page, contentId));
            await Assertions.Expect(cover).ToHaveCSSAsync("min-height", initialComputedHeight);
            var savedCover = Descendants(saved.RootElement.GetProperty("blocks")).Single(block => block.GetProperty("type").GetString() == "core/cover");
            Assert.Equal(heroId, savedCover.GetProperty("id").GetString());
            Assert.Equal(mediaId, savedCover.GetProperty("attrs").GetProperty("media").GetInt64());
            Assert.Equal(source, savedCover.GetProperty("attrs").GetProperty("src").GetString());
            Assert.Equal("bottom right", savedCover.GetProperty("attrs").GetProperty("contentPosition").GetString());
            var child = Assert.Single(savedCover.GetProperty("children").EnumerateArray());
            Assert.Equal("core/paragraph", child.GetProperty("type").GetString());
            Assert.Equal("center", child.GetProperty("attrs").GetProperty("align").GetString());
            Assert.Equal("large", child.GetProperty("attrs").GetProperty("fontSize").GetString());
            Assert.Equal(text, child.GetProperty("attrs").GetProperty("text").GetString());
            await CaptureViewportAsync(page, artifacts, "reopened.png");
            var front = await page.Context.NewPageAsync();
            try
            {
                await front.GotoAsync(permalink);
                var rendered = front.Locator("main .np-cover");
                await Assertions.Expect(rendered.Locator("img.np-cover__media")).ToHaveAttributeAsync("src", source);
                await Assertions.Expect(rendered.Locator(".np-cover__inner > p")).ToHaveTextAsync(text);
                await Assertions.Expect(rendered).ToHaveCSSAsync("align-items", "flex-end");
                await Assertions.Expect(rendered).ToHaveCSSAsync("justify-content", "flex-end");
                await CaptureViewportAsync(front, artifacts, "front.png");
            }
            finally
            {
                await front.CloseAsync();
            }
            await File.WriteAllTextAsync(Path.Combine(directory, "success.log"),
                $"{TimeProvider.System.GetUtcNow():O} Chromium {page.Context.Browser!.Version}：原 hero 说明编辑保存、盖字按钮、父 NodeSelection、同附件背景、居中大字子段落、撤销重做、九宫格右下、全高与恢复、内部编辑、保存重开和前台文本背景通过。", TestContext.Current.CancellationToken);
        }
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "failure.log"), exception.ToString(), TestContext.Current.CancellationToken);
            await CaptureViewportAsync(page, artifacts, "failure.png");
            throw;
        }
    }

    /// <summary>复用落地页与真实附件的双引用，验证媒体编辑草稿、资料更新、副本隔离与撤销重开。</summary>
    private static async Task CheckImageCropAsync(IPage page)
    {
        const string artifacts = "image-crop-netpress";
        var contentId = ContentIdOf(page.Url);
        var source = await UploadEditorImageAsync(page, $"crop-{Guid.NewGuid():N}", "原始替代文字", "原始说明", "原始描述");
        var sourceId = source.GetProperty("id").GetInt64();
        var sourceUrl = source.GetProperty("url").GetString()!;
        Assert.True(source.GetProperty("width").GetInt32() > 1 && source.GetProperty("height").GetInt32() > 1);
        var imageIndex = await page.Locator("figure.npe-image").CountAsync();
        // 在同一篇已发布文章附加两个真实附件引用，后续操作均通过作者界面完成。
        await page.EvaluateAsync("""
            async ({ contentId, sourceId, sourceUrl, alt, caption }) => {
              const ctx=JSON.parse(document.querySelector('script[data-np-ctx]').textContent);
              const url=ctx.apiBase+'/content/post/'+contentId, read=await fetch(url);
              if(!read.ok) throw new Error(await read.text());
              const post=await read.json();
              for(const id of ['croptarget','cropreference']) post.body.blocks.push({id,type:'core/image',attrs:{
                media:sourceId,src:sourceUrl,alt,caption}});
              const saved=await fetch(url,{method:'PUT',headers:{'Content-Type':'application/json',
                [ctx.csrf.header]:ctx.csrf.token},body:JSON.stringify({title:post.title,status:post.status,body:post.body})});
              if(!saved.ok) throw new Error(await saved.text());
            }
            """, new { contentId, sourceId, sourceUrl, alt = source.GetProperty("alt").GetString(), caption = source.GetProperty("caption").GetString() });
        await page.ReloadAsync();
        var target = page.Locator("figure.npe-image").Nth(imageIndex);
        var reference = page.Locator("figure.npe-image").Nth(imageIndex + 1);
        var targetImage = target.Locator(".npe-image__body img");
        var referenceImage = reference.Locator(".npe-image__body img");
        var crop = page.Locator(".npe-wbt__slot").GetByRole(AriaRole.Button, new() { Name = "裁剪", Exact = true });
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "编辑媒体", Exact = true });
        var save = dialog.GetByRole(AriaRole.Button, new() { Name = "保存", Exact = true });
        var writes = new List<IRequest>();
        EventHandler<IRequest> recordWrite = (_, request) =>
        {
            if (request.Method is "POST" or "PATCH" && new Uri(request.Url).AbsolutePath.StartsWith("/api/v1/media", StringComparison.Ordinal))
                writes.Add(request);
        };
        page.Request += recordWrite;
        try
        {
            var bytes = await page.APIRequest.GetAsync(sourceUrl);
            Assert.Equal(200, bytes.Status);
            var originalBytes = await bytes.BodyAsync();
            var bodyBefore = await FetchBodyAsync(page, contentId);
            var mediaBefore = await ReadSourceAsync();
            await OpenCropAsync();
            await Assertions.Expect(dialog).ToBeFocusedAsync();
            await Assertions.Expect(save).ToBeDisabledAsync();
            await CaptureViewportAsync(page, artifacts, "crop-loaded.png");
            var cropTab = dialog.GetByRole(AriaRole.Tab, new() { Name = "裁剪", Exact = true });
            var detailsTab = dialog.GetByRole(AriaRole.Tab, new() { Name = "详情", Exact = true });
            await cropTab.FocusAsync();
            await page.Keyboard.PressAsync("ArrowRight");
            await Assertions.Expect(detailsTab).ToBeFocusedAsync();
            await Assertions.Expect(detailsTab).ToHaveAttributeAsync("aria-selected", "true");
            await Assertions.Expect(dialog.GetByLabel("替代文字", new() { Exact = true })).ToHaveValueAsync("原始替代文字");
            await CaptureViewportAsync(page, artifacts, "crop-details.png");
            await dialog.GetByLabel("标题", new() { Exact = true }).FillAsync("取消的标题");
            await cropTab.ClickAsync();
            await SetSquareAsync();
            var handle = dialog.GetByRole(AriaRole.Button, new() { Name = "从右下角开始调整大小", Exact = true });
            await handle.FocusAsync();
            await page.Keyboard.PressAsync("Shift+ArrowLeft");
            await Assertions.Expect(save).ToBeEnabledAsync();
            await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
            var discard = page.GetByRole(AriaRole.Alertdialog, new() { Name = "放弃更改？", Exact = true });
            await Assertions.Expect(discard).ToBeVisibleAsync();
            await discard.GetByRole(AriaRole.Button, new() { Name = "放弃更改", Exact = true }).ClickAsync();
            await Assertions.Expect(dialog).ToHaveCountAsync(0);
            await Assertions.Expect(crop).ToBeFocusedAsync();
            Assert.Empty(writes);
            Assert.Equal(bodyBefore, await FetchBodyAsync(page, contentId));
            Assert.Equal(mediaBefore, await ReadSourceAsync());
            await Assertions.Expect(targetImage).ToHaveAttributeAsync("src", sourceUrl);
            await Assertions.Expect(referenceImage).ToHaveAttributeAsync("src", sourceUrl);

            // 只改资料走原附件 PATCH，不产生新的二进制副本。
            await OpenCropAsync();
            await detailsTab.ClickAsync();
            await Assertions.Expect(dialog.GetByLabel("标题", new() { Exact = true })).ToHaveValueAsync(source.GetProperty("title").GetString()!);
            await dialog.GetByLabel("标题", new() { Exact = true }).FillAsync("裁剪验收标题");
            await dialog.GetByLabel("替代文字", new() { Exact = true }).FillAsync("裁剪验收替代文字");
            await dialog.GetByLabel("说明文字", new() { Exact = true }).FillAsync("裁剪验收说明");
            await dialog.GetByLabel("描述", new() { Exact = true }).FillAsync("裁剪验收描述");
            var patched = page.WaitForResponseAsync(r => r.Request.Method == "PATCH" && new Uri(r.Url).AbsolutePath == $"/api/v1/media/{sourceId}");
            await save.ClickAsync();
            var patchResponse = await patched;
            Assert.Equal(200, patchResponse.Status);
            using (var patch = JsonDocument.Parse(await patchResponse.TextAsync()))
            {
                Assert.Equal(sourceId, patch.RootElement.GetProperty("id").GetInt64());
                Assert.Equal("裁剪验收标题", patch.RootElement.GetProperty("title").GetString());
                Assert.Equal("裁剪验收替代文字", patch.RootElement.GetProperty("alt").GetString());
                Assert.Equal("裁剪验收说明", patch.RootElement.GetProperty("caption").GetString());
                Assert.Equal("裁剪验收描述", patch.RootElement.GetProperty("description").GetString());
            }
            await Assertions.Expect(dialog).ToHaveCountAsync(0);
            Assert.Single(writes);
            await Assertions.Expect(targetImage).ToHaveAttributeAsync("src", sourceUrl);
            await Assertions.Expect(targetImage).ToHaveAttributeAsync("alt", "裁剪验收替代文字");
            await Assertions.Expect(referenceImage).ToHaveAttributeAsync("alt", "原始替代文字");
            await UpdateAsync(page);
            var metadataBaseline = await ReadSourceAsync();

            // 两次真实另存：第一次撤销回原 ID，再重新裁剪保存并重开。
            var firstCopy = await SaveCopyAsync();
            await UndoEditorAsync(page);
            await Assertions.Expect(targetImage).ToHaveAttributeAsync("src", sourceUrl);
            await Assertions.Expect(referenceImage).ToHaveAttributeAsync("src", sourceUrl);
            await Assertions.Expect(page.Locator(".npe-header__publish")).ToBeDisabledAsync();
            await AssertReferencesAsync(sourceId);
            await page.ReloadAsync();
            var secondCopy = await SaveCopyAsync();
            Assert.NotEqual(firstCopy.GetProperty("id").GetInt64(), secondCopy.GetProperty("id").GetInt64());
            await UpdateAsync(page);
            await page.ReloadAsync();
            await Assertions.Expect(targetImage).ToHaveAttributeAsync("src", secondCopy.GetProperty("url").GetString()!);
            await Assertions.Expect(referenceImage).ToHaveAttributeAsync("src", sourceUrl);
            await Assertions.Expect(reference.Locator("figcaption")).ToHaveTextAsync("原始说明");
            await AssertReferencesAsync(secondCopy.GetProperty("id").GetInt64());
            Assert.Equal(metadataBaseline, await ReadSourceAsync());
            var originalAfter = await page.APIRequest.GetAsync(sourceUrl);
            Assert.Equal(200, originalAfter.Status);
            Assert.Equal(originalBytes, await originalAfter.BodyAsync());
            await OpenCropAsync();
            await Assertions.Expect(save).ToBeDisabledAsync();
            await CaptureViewportAsync(page, artifacts, "reopened.png");
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(dialog).ToHaveCountAsync(0);
            await Assertions.Expect(crop).ToBeFocusedAsync();
            Assert.Equal(3, writes.Count);
            await File.WriteAllTextAsync(Path.Combine(RepoPaths.Artifacts, artifacts, "success.log"),
                $"{TimeProvider.System.GetUtcNow():O} Chromium {page.Context.Browser!.Version}：真实 PNG 双引用、裁剪/详情标签与键盘、取消零写入、资料 PATCH 原 ID、旋转与正方形另存 201、新 ID、原件字节和第二引用保留、撤销恢复原 ID、再次保存重开通过。", TestContext.Current.CancellationToken);
        }
        catch
        {
            await CaptureViewportAsync(page, artifacts, "failure.png");
            throw;
        }
        finally
        {
            page.Request -= recordWrite;
        }

        async Task OpenCropAsync()
        {
            await target.Locator(".npe-image__body img").ClickAsync();
            await crop.ClickAsync();
            await Assertions.Expect(dialog).ToBeVisibleAsync();
        }

        async Task SetSquareAsync()
        {
            await dialog.GetByRole(AriaRole.Button, new() { Name = "顺时针旋转 90°", Exact = true }).ClickAsync();
            await dialog.GetByRole(AriaRole.Combobox, new() { Name = "纵横比", Exact = true }).SelectOptionAsync("1:1");
        }

        async Task<JsonElement> SaveCopyAsync()
        {
            await OpenCropAsync();
            await Assertions.Expect(dialog.GetByRole(AriaRole.Combobox, new() { Name = "纵横比", Exact = true })).ToHaveValueAsync("free");
            await SetSquareAsync();
            await save.FocusAsync();
            await page.Keyboard.PressAsync("Tab");
            await Assertions.Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "键盘快捷键", Exact = true })).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Shift+Tab");
            await Assertions.Expect(save).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("ControlOrMeta+z");
            await Assertions.Expect(dialog.GetByRole(AriaRole.Combobox, new() { Name = "纵横比", Exact = true })).ToHaveValueAsync("free");
            await page.Keyboard.PressAsync("ControlOrMeta+Shift+z");
            await Assertions.Expect(dialog.GetByRole(AriaRole.Combobox, new() { Name = "纵横比", Exact = true })).ToHaveValueAsync("1:1");
            await CaptureViewportAsync(page, artifacts, "crop-square.png");
            var edited = page.WaitForResponseAsync(r => r.Request.Method == "POST" && new Uri(r.Url).AbsolutePath == $"/api/v1/media/{sourceId}/edit-copy");
            await save.ClickAsync();
            var response = await edited;
            Assert.Equal(201, response.Status);
            using var request = JsonDocument.Parse(response.Request.PostData!);
            var operations = request.RootElement.GetProperty("operations").EnumerateArray().ToArray();
            Assert.Contains(operations, op => op.TryGetProperty("rotationDegrees", out var angle) && angle.GetInt32() == 90);
            Assert.Contains(operations, op => op.TryGetProperty("crop", out var rect) && rect.GetProperty("width").GetInt32() == rect.GetProperty("height").GetInt32());
            using var saved = JsonDocument.Parse(await response.TextAsync());
            var copy = saved.RootElement.Clone();
            Assert.NotEqual(sourceId, copy.GetProperty("id").GetInt64());
            Assert.NotEqual(sourceUrl, copy.GetProperty("url").GetString());
            Assert.Equal(copy.GetProperty("width").GetInt32(), copy.GetProperty("height").GetInt32());
            await Assertions.Expect(dialog).ToHaveCountAsync(0);
            await Assertions.Expect(targetImage).ToHaveAttributeAsync("src", copy.GetProperty("url").GetString()!);
            await Assertions.Expect(referenceImage).ToHaveAttributeAsync("src", sourceUrl);
            return copy;
        }

        async Task<string> ReadSourceAsync()
        {
            var response = await page.APIRequest.GetAsync($"/api/v1/media/{sourceId}?editContext=1");
            Assert.Equal(200, response.Status);
            return await response.TextAsync();
        }

        async Task AssertReferencesAsync(long targetId)
        {
            using var body = JsonDocument.Parse(await FetchBodyAsync(page, contentId));
            var blocks = Descendants(body.RootElement.GetProperty("blocks")).ToArray();
            Assert.Equal(targetId, blocks.Single(b => b.GetProperty("id").GetString() == "croptarget").GetProperty("attrs").GetProperty("media").GetInt64());
            var original = blocks.Single(b => b.GetProperty("id").GetString() == "cropreference").GetProperty("attrs");
            Assert.Equal(sourceId, original.GetProperty("media").GetInt64());
            Assert.Equal(sourceUrl, original.GetProperty("src").GetString());
            Assert.Equal("原始替代文字", original.GetProperty("alt").GetString());
            Assert.Equal("原始说明", original.GetProperty("caption").GetString());
        }
    }

    private static IEnumerable<JsonElement> Descendants(JsonElement blocks)
    {
        foreach (var block in blocks.EnumerateArray())
        {
            yield return block;
            if (block.TryGetProperty("children", out var children))
            {
                foreach (var child in Descendants(children))
                {
                    yield return child;
                }
            }
        }
    }
}
