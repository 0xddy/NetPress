using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>同一站点、同一篇文章验证区块锁的真实交互、嵌套继承、历史与前后台往返。</summary>
public sealed class EditorLockTests(HostFixture host) : E2EFlow(host)
{
    private const string ParagraphText = "锁定后仍可编辑的段落";
    private const string EditedText = ParagraphText + "，文字修改成功。";
    private const string SiblingText = "同级移动参照段落";
    private const string ChildText = "组内第一段";
    private const string NestedText = "嵌套组内段落";

    /// <summary>一个站点中从 UI 锁定开始，直到保存重开及匿名前台输出。</summary>
    [Fact]
    public async Task 区块锁定保留文字编辑_限制结构操作_嵌套模板锁保存重开撤销及前台输出()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        page.PageError += static (_, error) => Console.WriteLine("[block-lock 页面错误] " + error);
        var id = await SeedAsync(page);
        await page.GotoAsync("/admin/content/post/" + id.ToString(CultureInfo.InvariantCulture) + "?editor=block");
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        var paragraph = page.Locator(".npe-doc > p").Filter(new() { HasText = ParagraphText });
        var topParagraphs = page.Locator(".npe-doc > p");
        var group = page.Locator(".npe-doc > .npe-group");
        var child = group.Locator(":scope > p");
        var nested = group.Locator(".npe-group > p");
        var toolbar = page.Locator(".npe-wbt[role=toolbar]");

        // 所有锁通过真实工具栏设置；初始 REST 正文没有预置锁。
        await paragraph.ClickAsync();
        var menu = await OpenOptionsAsync(page);
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "锁定", Exact = true }).ClickAsync();
        var dialog = await LockDialogAsync(page, "段落");
        await Assertions.Expect(dialog.Locator("legend")).ToHaveTextAsync("选择您想要锁定的功能");
        await Assertions.Expect(dialog.GetByRole(AriaRole.Switch)).ToHaveCountAsync(0);
        await Assertions.Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true })).ToBeDisabledAsync();
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "全部锁定", Exact = true }).CheckAsync();
        await ExpectLockOptionsAsync(dialog, move: true, remove: true);
        await ScreenshotAsync(page, "01-paragraph-dialog.png");
        await ApplyAsync(dialog);
        await ExpectMoveLockedAsync(page);
        menu = await OpenOptionsAsync(page);
        await ExpectRemovalHiddenAsync(menu);
        var unlockItem = menu.GetByRole(AriaRole.Menuitem, new() { Name = "解锁", Exact = true });
        await ExpectVisibleAsync(unlockItem);
        await Assertions.Expect(unlockItem).ToBeEnabledAsync();
        await ScreenshotAsync(page, "02-paragraph-options.png");
        await CloseMenuAsync(page);

        await ExpectDeleteBlockedAsync(page, paragraph, ParagraphText);
        await PlaceCaretAtEndAsync(paragraph);
        await page.Keyboard.TypeAsync("，文字修改成功。");
        await Assertions.Expect(paragraph).ToHaveTextAsync(EditedText);
        await Assertions.Expect(toolbar).ToHaveCountAsync(0);
        await RestoreToolbarAsync(paragraph);
        await ExpectMoveLockedAsync(page);

        await page.Locator(".npe-header__overview-toggle").ClickAsync();
        var row = page.Locator(".npe-lv tr[role=row][aria-level='1']").First;
        await ExpectLockedRowAsync(row);
        await Assertions.Expect(row).ToHaveAttributeAsync("draggable", "false");
        await row.GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        menu = page.GetByRole(AriaRole.Menu);
        await ExpectVisibleAsync(menu);
        await ExpectRemovalHiddenAsync(menu);
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitem, new() { Name = "下移", Exact = true })).ToHaveCountAsync(0);
        await ScreenshotAsync(page, "03-list-view-lock.png");
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "解锁", Exact = true }).ClickAsync();
        dialog = await LockDialogAsync(page, "段落");
        await ExpectLockOptionsAsync(dialog, move: true, remove: true);
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "全部锁定", Exact = true }).UncheckAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await ExpectLockedRowAsync(row);
        await page.Locator(".npe-list-view-panel").GetByRole(AriaRole.Button, new() { Name = "关闭", Exact = true }).ClickAsync();

        // 仅移除锁允许同父级移动，移动锁要阻断仍有目的位置的快捷键。
        await paragraph.ClickAsync();
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "解锁", Exact = true }).ClickAsync();
        dialog = await LockDialogAsync(page, "段落");
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移动", Exact = true }).UncheckAsync();
        await Assertions.Expect(dialog.GetByRole(AriaRole.Checkbox, new() { Name = "全部锁定", Exact = true }))
            .ToHaveAttributeAsync("aria-checked", "mixed");
        await ApplyAsync(dialog);
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "下移", Exact = true }).ClickAsync();
        await Assertions.Expect(topParagraphs).ToHaveTextAsync([SiblingText, EditedText]);
        await page.Keyboard.PressAsync("Control+Alt+ArrowUp");
        await Assertions.Expect(topParagraphs).ToHaveTextAsync([EditedText, SiblingText]);
        await RestoreToolbarAsync(paragraph);
        menu = await OpenOptionsAsync(page);
        await ExpectRemovalHiddenAsync(menu);
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "解锁", Exact = true }).ClickAsync();
        dialog = await LockDialogAsync(page, "段落");
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移动", Exact = true }).CheckAsync();
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移除", Exact = true }).UncheckAsync();
        await ApplyAsync(dialog);
        await ExpectMoveLockedAsync(page);
        await page.Keyboard.PressAsync("Control+Alt+ArrowDown");
        await Assertions.Expect(topParagraphs).ToHaveTextAsync([EditedText, SiblingText]);

        // 仅移动锁仍允许变换、组合及删除，逐项真实执行并撤销。
        await RestoreToolbarAsync(paragraph);
        await toolbar.Locator(".npe-wbt__switcher button").ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new() { Name = "标题", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > h2")).ToHaveTextAsync(EditedText);
        await UndoAsync(page);
        await Assertions.Expect(paragraph).ToHaveTextAsync(EditedText);
        await paragraph.ClickAsync();
        menu = await OpenOptionsAsync(page);
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^剪切") })).ToBeEnabledAsync();
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "组合", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group").First.Locator(":scope > p")).ToHaveTextAsync(EditedText);
        await UndoAsync(page);
        await Assertions.Expect(group).ToHaveCountAsync(1);
        await paragraph.ClickAsync();
        menu = await OpenOptionsAsync(page);
        await menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^删除") }).ClickAsync();
        await Assertions.Expect(paragraph).ToHaveCountAsync(0);
        await UndoAsync(page);
        await Assertions.Expect(paragraph).ToHaveTextAsync(EditedText);
        await paragraph.ClickAsync();
        await OpenUnlockAsync(page);
        dialog = await LockDialogAsync(page, "段落");
        await ExpectLockOptionsAsync(dialog, move: true, remove: false);
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移除", Exact = true }).CheckAsync();
        await ApplyAsync(dialog);

        // 组锁应用到所有内部区块，直接子块及第二层后代都受约束。
        await SelectGroupAsync(page);
        menu = await OpenOptionsAsync(page);
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "锁定", Exact = true }).ClickAsync();
        dialog = await LockDialogAsync(page, "组");
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "全部锁定", Exact = true }).CheckAsync();
        await dialog.GetByRole(AriaRole.Switch, new() { Name = "应用于所有内部区块", Exact = true }).CheckAsync();
        await ScreenshotAsync(page, "04-group-dialog.png");
        await ApplyAsync(dialog);
        await ExpectTemplateRestrictionsAsync(page, child, ChildText);
        await ExpectTemplateRestrictionsAsync(page, nested, NestedText);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), groupMove: true, groupRemove: true, templateLock: "all");
        await page.ReloadAsync();
        await ExpectVisibleAsync(child);
        await paragraph.ClickAsync();
        await OpenUnlockAsync(page);
        dialog = await LockDialogAsync(page, "段落");
        await ExpectLockOptionsAsync(dialog, move: true, remove: true);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "取消", Exact = true }).ClickAsync();
        await ExpectTemplateRestrictionsAsync(page, nested, NestedText);

        // insert 只限制内部新增与删除，同级移动在保存重开后仍可用。
        await SelectGroupAsync(page);
        await OpenUnlockAsync(page);
        dialog = await LockDialogAsync(page, "组");
        await ExpectLockOptionsAsync(dialog, move: true, remove: true);
        await Assertions.Expect(dialog.GetByRole(AriaRole.Switch)).ToBeCheckedAsync();
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移动", Exact = true }).UncheckAsync();
        await ApplyAsync(dialog);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), groupMove: false, groupRemove: true, templateLock: "insert");
        await page.ReloadAsync();
        await ExpectVisibleAsync(child);
        await child.ClickAsync();
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "下移", Exact = true }).ClickAsync();
        await Assertions.Expect(group.Locator(":scope > *")).ToHaveTextAsync([NestedText, ChildText]);
        await page.Keyboard.PressAsync("Control+Alt+ArrowUp");
        await Assertions.Expect(group.Locator(":scope > *")).ToHaveTextAsync([ChildText, NestedText]);
        await RestoreToolbarAsync(child);
        await ExpectInsertionDisabledAsync(page);
        await ExpectDeleteBlockedAsync(page, child, ChildText);

        // 解锁内部结构后可新增，撤销锁修改应恢复整个模板限制。
        await SelectGroupAsync(page);
        await OpenUnlockAsync(page);
        dialog = await LockDialogAsync(page, "组");
        await ExpectLockOptionsAsync(dialog, move: false, remove: true);
        await Assertions.Expect(dialog.GetByRole(AriaRole.Switch)).ToBeCheckedAsync();
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移除", Exact = true }).UncheckAsync();
        await ApplyAsync(dialog);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), groupMove: false, groupRemove: false, templateLock: "false");
        await child.ClickAsync();
        await page.Keyboard.PressAsync("Control+Alt+y");
        await Assertions.Expect(group.Locator(":scope > *")).ToHaveCountAsync(3);
        await UndoAsync(page);
        await Assertions.Expect(group.Locator(":scope > *")).ToHaveTextAsync([ChildText, NestedText]);
        await UndoAsync(page);
        await child.ClickAsync();
        await ExpectInsertionDisabledAsync(page);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), groupMove: false, groupRemove: true, templateLock: "insert");

        // 关闭内部开关清除模板锁；再恢复全部锁定作为最终发布状态。
        await SelectGroupAsync(page);
        await OpenUnlockAsync(page);
        dialog = await LockDialogAsync(page, "组");
        await dialog.GetByRole(AriaRole.Switch, new() { Name = "应用于所有内部区块", Exact = true }).UncheckAsync();
        await ApplyAsync(dialog);
        await SaveDraftAsync(page);
        AssertBody(await FetchBodyAsync(page, id), groupMove: false, groupRemove: true, templateLock: null);
        await page.ReloadAsync();
        await ExpectVisibleAsync(child);
        await SelectGroupAsync(page);
        await OpenUnlockAsync(page);
        dialog = await LockDialogAsync(page, "组");
        await Assertions.Expect(dialog.GetByRole(AriaRole.Switch)).Not.ToBeCheckedAsync();
        await dialog.GetByRole(AriaRole.Checkbox, new() { Name = "全部锁定", Exact = true }).CheckAsync();
        await dialog.GetByRole(AriaRole.Switch).CheckAsync();
        await ApplyAsync(dialog);
        await SaveDraftAsync(page);
        await page.ReloadAsync();
        await ExpectVisibleAsync(child);
        AssertBody(await FetchBodyAsync(page, id), groupMove: true, groupRemove: true, templateLock: "all");
        await ExpectTemplateRestrictionsAsync(page, nested, NestedText);
        await ScreenshotAsync(page, "05-reopened-locks.png");

        await PublishAsync(page);
        await using var guest = await VisitAsync();
        await guest.Page.GotoAsync(await PermalinkAsync(page, id));
        foreach (var text in new[] { EditedText, SiblingText, ChildText, NestedText })
        {
            await ExpectVisibleAsync(guest.Page.GetByText(text, new() { Exact = true }));
        }

        await ScreenshotAsync(guest.Page, "06-published-content.png");
    }

    /// <summary>仅用 REST 建立未锁定的初始文章，后续全部锁修改均经产品 UI。</summary>
    private static async Task<long> SeedAsync(IPage page)
    {
        var created = await page.EvaluateAsync<JsonElement>(
            """
            async (title) => {
              const script = document.querySelector('script[data-np-ctx]');
              const ctx = script ? JSON.parse(script.textContent) : null;
              const meta = document.querySelector("meta[name='np-csrf']");
              const header = ctx?.csrf?.header ?? meta?.dataset.header ?? 'X-CSRF-Token';
              const token = ctx?.csrf?.token ?? meta?.content ?? '';
              if (!token) throw new Error('缺少 CSRF 令牌');
              const response = await fetch((ctx?.apiBase ?? '/api/v1') + '/content/post', {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', Accept: 'application/json', [header]: token },
                body: JSON.stringify({ title, status: 'draft', body: { v: 1, blocks: [
                  { id: 'lockpara', type: 'core/paragraph', attrs: { text: '锁定后仍可编辑的段落' } },
                  { id: 'sibling1', type: 'core/paragraph', attrs: { text: '同级移动参照段落' } },
                  { id: 'lockgrp1', type: 'core/group', children: [
                    { id: 'child001', type: 'core/paragraph', attrs: { text: '组内第一段' } },
                    { id: 'innergrp', type: 'core/group', children: [
                      { id: 'nested01', type: 'core/paragraph', attrs: { text: '嵌套组内段落' } }
                    ] }
                  ] }
                ] } }),
              });
              const text = await response.text();
              if (!response.ok) throw new Error('创建锁定场景文章失败 ' + response.status + ' ' + text.slice(0, 400));
              return JSON.parse(text);
            }
            """,
            "区块锁定验收 " + Guid.NewGuid().ToString("N")[..8]);
        return created.GetProperty("id").GetInt64();
    }

    /// <summary>打开当前区块的真实选项菜单。</summary>
    private static async Task<ILocator> OpenOptionsAsync(IPage page)
    {
        await page.Locator(".npe-wbt[role=toolbar]").GetByRole(AriaRole.Button, new() { Name = "选项", Exact = true }).ClickAsync();
        var menu = page.GetByRole(AriaRole.Menu);
        await ExpectVisibleAsync(menu);
        return menu;
    }

    /// <summary>用选项菜单打开解锁设置，兼容仅移除锁仍显示移动按钮的情形。</summary>
    private static async Task OpenUnlockAsync(IPage page)
    {
        var menu = await OpenOptionsAsync(page);
        await menu.GetByRole(AriaRole.Menuitem, new() { Name = "解锁", Exact = true }).ClickAsync();
    }

    /// <summary>确认指定区块的锁定弹窗已出现。</summary>
    private static async Task<ILocator> LockDialogAsync(IPage page, string blockName)
    {
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "锁定 " + blockName, Exact = true });
        await ExpectVisibleAsync(dialog);
        return dialog;
    }

    /// <summary>断言两项独立锁的复选框值。</summary>
    private static async Task ExpectLockOptionsAsync(ILocator dialog, bool move, bool remove)
    {
        await Assertions.Expect(dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移动", Exact = true }))
            .ToBeCheckedAsync(new() { Checked = move });
        await Assertions.Expect(dialog.GetByRole(AriaRole.Checkbox, new() { Name = "锁定移除", Exact = true }))
            .ToBeCheckedAsync(new() { Checked = remove });
    }

    /// <summary>应用锁设置并等待弹窗卸载。</summary>
    private static async Task ApplyAsync(ILocator dialog)
    {
        await dialog.GetByRole(AriaRole.Button, new() { Name = "应用", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
    }

    /// <summary>关闭菜单，确认键盘事件随后交给画布。</summary>
    private static async Task CloseMenuAsync(IPage page)
    {
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.GetByRole(AriaRole.Menu)).ToHaveCountAsync(0);
    }

    /// <summary>移动锁用闭锁图标的解锁按钮替换移动与拖动入口。</summary>
    private static async Task ExpectMoveLockedAsync(IPage page)
    {
        var toolbar = page.Locator(".npe-wbt[role=toolbar]");
        var unlock = toolbar.GetByRole(AriaRole.Button, new() { Name = "解锁", Exact = true });
        await ExpectVisibleAsync(unlock);
        await Assertions.Expect(unlock).ToBeEnabledAsync();
        await Assertions.Expect(toolbar.Locator(".npe-wbt__mover-btn, .npe-wbt__drag")).ToHaveCountAsync(0);
    }

    /// <summary>删除和剪切应从菜单隐藏，包含带快捷键的菜单项。</summary>
    private static async Task ExpectRemovalHiddenAsync(ILocator menu)
    {
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^(删除|剪切)") })).ToHaveCountAsync(0);
    }

    /// <summary>列表视图显示 lock-small 图标及行、按钮可访问描述。</summary>
    private static async Task ExpectLockedRowAsync(ILocator row)
    {
        await ExpectVisibleAsync(row.Locator(".npe-lv__lock svg"));
        await Assertions.Expect(row).ToHaveAccessibleDescriptionAsync("此区块已锁定。");
        await Assertions.Expect(row.Locator(".npe-lv__button")).ToHaveAccessibleDescriptionAsync("此区块已锁定。");
    }

    /// <summary>真实整块选择后按原生 Delete，受保护区块的文字和结构都应保留。</summary>
    private static async Task ExpectDeleteBlockedAsync(IPage page, ILocator block, string text)
    {
        await block.ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(block).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));
        await page.Keyboard.PressAsync("Delete");
        await Assertions.Expect(block).ToHaveTextAsync(text);
        await Assertions.Expect(block).ToHaveClassAsync(new Regex("ProseMirror-selectednode"));
    }

    /// <summary>从列表视图选中唯一顶层组，避免点击文字上方的浮动工具栏。</summary>
    private static async Task SelectGroupAsync(IPage page)
    {
        await page.Locator(".npe-header__overview-toggle").ClickAsync();
        var row = page.Locator(".npe-lv tr[role=row][aria-level='1']")
            .Filter(new() { Has = page.GetByText("组", new() { Exact = true }) });
        await row.Locator(".npe-lv__button").ClickAsync();
        await page.Locator(".npe-list-view-panel").GetByRole(AriaRole.Button, new() { Name = "关闭", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".npe-doc > .npe-group"))
            .ToHaveClassAsync(new Regex("ProseMirror-selectednode"));
    }

    /// <summary>内部模板锁禁止副本及前后插入，同时隐藏删除与剪切。</summary>
    private static async Task ExpectInsertionDisabledAsync(IPage page)
    {
        var menu = await OpenOptionsAsync(page);
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^创建副本") })).ToBeDisabledAsync();
        await Assertions.Expect(menu.GetByRole(AriaRole.Menuitem, new() { NameRegex = new Regex("^在(之前|之后)添加") })).ToHaveCountAsync(0);

        await ExpectRemovalHiddenAsync(menu);
        await CloseMenuAsync(page);
    }

    /// <summary>继承 all 的子块经菜单、快捷键与原生按键都不能修改结构。</summary>
    private static async Task ExpectTemplateRestrictionsAsync(IPage page, ILocator block, string text)
    {
        await block.ClickAsync();
        await ExpectMoveLockedAsync(page);
        await ExpectInsertionDisabledAsync(page);
        await ExpectDeleteBlockedAsync(page, block, text);
        await PlaceCaretAtEndAsync(block);
        var group = page.Locator(".npe-doc > .npe-group");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Control+Alt+y");
        await page.Keyboard.PressAsync("ControlOrMeta+Shift+d");
        await Assertions.Expect(group.Locator("p")).ToHaveTextAsync([ChildText, NestedText]);
        await Assertions.Expect(group.Locator(".npe-group")).ToHaveCountAsync(1);
        await Assertions.Expect(block).ToHaveTextAsync(text);
        await RestoreToolbarAsync(block);
    }

    /// <summary>在锁住结构的正文中定位插入点，后续按键验证由编辑器处理。</summary>
    private static async Task PlaceCaretAtEndAsync(ILocator block) =>
        await block.EvaluateAsync("""
            element => {
              element.closest('.npe-doc').focus();
              element.ownerDocument.getSelection().collapse(element, element.childNodes.length);
            }
            """);

    /// <summary>输入或方向键后以两次不同坐标的真实移动退出输入态，保留文字及区块选区。</summary>
    private static async Task RestoreToolbarAsync(ILocator block)
    {
        // 原生首次鼠标移动只记录坐标，第二次实际移动才恢复浮动工具栏。
        await block.HoverAsync(new() { Position = new() { X = 4, Y = 4 } });
        await block.HoverAsync(new() { Position = new() { X = 12, Y = 4 } });
    }

    /// <summary>通过外壳撤销按钮恢复历史。</summary>
    private static Task UndoAsync(IPage page) =>
        page.Locator(".npe-app__header").GetByRole(AriaRole.Button, new() { Name = "撤销", Exact = true }).ClickAsync();

    /// <summary>读取真正保存的正文，精确验证锁、模板锁、区块身份、层级和文字。</summary>
    private static void AssertBody(string body, bool groupMove, bool groupRemove, string? templateLock)
    {
        using var document = JsonDocument.Parse(body);
        var blocks = document.RootElement.GetProperty("blocks").EnumerateArray().ToArray();
        Assert.Equal(["lockpara", "sibling1", "lockgrp1"], blocks.Select(block => block.GetProperty("id").GetString()));
        Assert.Equal(["core/paragraph", "core/paragraph", "core/group"], blocks.Select(block => block.GetProperty("type").GetString()));
        Assert.Equal(EditedText, blocks[0].GetProperty("attrs").GetProperty("text").GetString());
        Assert.Equal(SiblingText, blocks[1].GetProperty("attrs").GetProperty("text").GetString());
        var paragraphLock = blocks[0].GetProperty("attrs").GetProperty("lock");
        Assert.True(paragraphLock.GetProperty("move").GetBoolean());
        Assert.True(paragraphLock.GetProperty("remove").GetBoolean());
        var attrs = blocks[2].GetProperty("attrs");
        Assert.Equal(groupMove, attrs.GetProperty("lock").GetProperty("move").GetBoolean());
        Assert.Equal(groupRemove, attrs.GetProperty("lock").GetProperty("remove").GetBoolean());
        if (templateLock is null)
        {
            Assert.False(attrs.TryGetProperty("templateLock", out var value) && value.ValueKind != JsonValueKind.Null);
        }
        else
        {
            var value = attrs.GetProperty("templateLock");
            Assert.Equal(templateLock, value.ValueKind == JsonValueKind.False ? "false" : value.GetString());
        }

        var children = blocks[2].GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(["child001", "innergrp"], children.Select(block => block.GetProperty("id").GetString()));
        Assert.Equal(ChildText, children[0].GetProperty("attrs").GetProperty("text").GetString());
        Assert.Equal("core/group", children[1].GetProperty("type").GetString());
        var nested = Assert.Single(children[1].GetProperty("children").EnumerateArray());
        Assert.Equal("nested01", nested.GetProperty("id").GetString());
        Assert.Equal(NestedText, nested.GetProperty("attrs").GetProperty("text").GetString());
    }

    /// <summary>字体就绪、浮层定位稳定后禁用动画截图，供锁定弹窗、列表与前台视觉验收。</summary>
    private static async Task ScreenshotAsync(IPage page, string fileName)
    {
        await page.EvaluateAsync("() => document.fonts.ready.then(() => undefined)");
        var overlay = page.Locator("[role=dialog]:visible, [role=menu]:visible").Last;
        var target = await overlay.CountAsync() > 0 ? overlay : page.Locator("body");
        var element = await target.ElementHandleAsync();
        Assert.NotNull(element);
        await element.WaitForElementStateAsync(ElementState.Stable);
        var directory = Path.Combine(RepoPaths.Root, "artifacts", "block-lock");
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new PageScreenshotOptions
        {
            Path = Path.Combine(directory, fileName),
            Animations = ScreenshotAnimations.Disabled,
        });
    }
}
