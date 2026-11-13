import { render } from "preact";
import { __, type BlockTree } from "@netpress/editor-sdk";
import { undo, redo } from "prosemirror-history";
import { PatternRefPanel } from "../inspector/PatternRefPanel";
import { RelatedEditorContext } from "../app/related-editor";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { setBlockLock } from "../canvas/locks";
import { createCanvas, type Canvas } from "../canvas/create";
import type { PatternService } from "../patterns/service";
import { PATTERN_REF_DEFINITION, fakePatternService, patternInfo } from "../patterns/testing";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { BlockToolbar } from "./BlockToolbar";
import { BlockTools } from "./BlockTools";

const THREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/heading", attrs: { text: "二", level: 2 } },
    { id: "c", type: "core/paragraph", attrs: { text: "三" } },
  ],
};

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];
const canvases: Canvas[] = [];

async function setup(
  select: (canvas: Canvas) => void,
  patterns?: PatternService,
  options: {
    tree?: BlockTree;
    definitions?: readonly BlockDefinition[];
    onLockBlock?: (id: string) => void;
  } = {},
) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const said: string[] = [];
  const canvas = createCanvas(host, {
    definitions: options.definitions ?? [...CORE_BLOCKS, PATTERN_REF_DEFINITION],
    tree: options.tree ?? THREE,
    patterns,
  });
  canvases.push(canvas);
  const store = createStore(canvas, null);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  select(canvas);
  store.notify();
  const openEditor = vi.fn();
  render(
    <RelatedEditorContext.Provider value={openEditor}>
      <BlockToolbar
        store={store}
        container={host}
        announce={(t) => said.push(t)}
        onLockBlock={options.onLockBlock}
      />
    </RelatedEditorContext.Provider>,
    ui,
  );
  await flush();
  return { canvas, store, ui, said, openEditor };
}

afterEach(() => {
  for (const el of mounts) render(null, el);
  for (const canvas of canvases.splice(0)) canvas.view.destroy();
  for (const el of mounts) el.remove();
  mounts = [];
});

function click(root: ParentNode, label: string): void {
  const button = root.querySelector<HTMLElement>(`[aria-label="${label}"]`)
    ?? [...root.querySelectorAll<HTMLElement>("button,a")].find(element => element.textContent === label);
  if (!button) throw new Error(`没有「${label}」`);
  button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

describe("区块工具栏", () => {
  it("代码宽度只提供普通与宽幅，重复宽幅取消且正文与语言保持原样", async () => {
    const { ui, canvas, store } = await setup(
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      undefined,
      {
        tree: {
          v: 1,
          blocks: [
            {
              id: "code",
              type: "core/code",
              attrs: { text: "  <tag>\n\n &\t文字", language: "html" },
            },
          ],
        },
      },
    );
    render(<BlockTools store={store} container={null} fixed announce={() => {}} />, ui);
    await flush();
    const open = async () => {
      click(ui, "对齐");
      await flush();
    };
    const items = () => [...document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')];
    await open();
    expect(items().map((item) => item.textContent)).toEqual(["无", "宽幅"]);
    items()[1]!.click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.blockWidth).toBe("wide");
    await open();
    expect(items()[1]!.getAttribute("aria-checked")).toBe("true");
    items()[1]!.click();
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs).toEqual({
      text: "  <tag>\n\n &\t文字",
      language: "html",
    });
    expect(ui.querySelector('[aria-label="对齐文字"]')).toBeNull();
  });

  it("锁定菜单本地打开弹窗，应用后菜单改为解锁，移除锁仍允许同父级移动", async () => {
    const { ui, canvas } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    click(ui, "选项");
    await flush();
    const lockItem = [...ui.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "锁定",
    )!;
    lockItem.click();
    await flush();
    const dialog = document.querySelector('.npe-block-lock[role="dialog"]')!;
    expect(dialog.getAttribute("aria-label")).toBe("锁定 标题");
    [...dialog.querySelectorAll<HTMLInputElement>("input")]
      .find((input) => input.labels?.[0]?.textContent === "锁定移除")!
      .click();
    await flush();
    dialog.querySelector<HTMLButtonElement>('[type="submit"]')!.click();
    await flush();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    click(ui, "选项");
    await flush();
    expect(ui.querySelector('[role="menu"]')!.textContent).toContain("解锁");
    expect(ui.querySelector('[role="menu"]')!.textContent).not.toContain("删除");
    expect(ui.querySelector('[role="menu"]')!.textContent).not.toContain("剪切");
    click(ui, "选项");
    await flush();
    click(ui, "标题，变换为");
    await flush();
    expect(
      [...ui.querySelectorAll('[role="menuitemradio"]')].map((item) => item.textContent),
    ).toEqual(["标题"]);
    expect(ui.querySelector('[role="menu"]')!.textContent).not.toContain("包进");
    click(ui, "标题，变换为");
    await flush();
    click(ui, "下移");
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((block) => block.id)).toEqual([
      "a",
      "c",
      "b",
    ]);
  });

  it("移动锁用解锁入口替代上下移，交由外壳打开，并保留删除与不同类型转换", async () => {
    const onLockBlock = vi.fn();
    const { ui, canvas } = await setup(
      (c) => {
        c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4)));
        setBlockLock("b", { move: true, remove: false })(c.view.state, c.view.dispatch);
      },
      undefined,
      { onLockBlock },
    );
    expect(ui.querySelector('[aria-label="上移"]')).toBeNull();
    expect(ui.querySelector('[aria-label="下移"]')).toBeNull();
    expect(ui.querySelector('[aria-label="解锁"] svg')!.getAttribute("width")).toBe("24");
    click(ui, "解锁");
    await flush();
    expect(onLockBlock).toHaveBeenCalledWith("b");
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    click(ui, "选项");
    await flush();
    expect(ui.querySelector('[role="menu"]')!.textContent).toContain("删除");
    const unlock = [...ui.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "解锁",
    )!;
    unlock.click();
    await flush();
    expect(onLockBlock).toHaveBeenCalledTimes(2);
    click(ui, "标题，变换为");
    await flush();
    expect(
      [...ui.querySelectorAll('[role="menuitemradio"]')].map((item) => item.textContent),
    ).toEqual(["段落", "标题", "列表", "引用", "引文", "代码", __("Blocks.Columns"), __("Finite.Details")]);
    ui.querySelector<HTMLButtonElement>('[role="menuitemradio"]')!.click();
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[1]!.type).toBe("core/paragraph");
  });

  it("继承锁隐藏移动、删除和不同类型转换，显式解锁后恢复", async () => {
    const { ui, canvas } = await setup(
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 2))),
      undefined,
      {
        tree: {
          v: 1,
          blocks: [
            { id: "g", type: "core/group", attrs: { templateLock: "all" }, children: THREE.blocks },
          ],
        },
      },
    );
    expect(ui.querySelector('[aria-label="上移"]')).toBeNull();
    expect(ui.querySelector('[aria-label="解锁"]')).not.toBeNull();
    click(ui, "段落，变换为");
    await flush();
    expect(
      [...ui.querySelectorAll('[role="menuitemradio"]')].map((item) => item.textContent),
    ).toEqual(["段落"]);
    expect(ui.querySelector('[role="menu"]')!.textContent).not.toContain("包进");
    click(ui, "段落，变换为");
    await flush();
    setBlockLock("a", { move: false, remove: false })(canvas.view.state, canvas.view.dispatch);
    await flush();
    expect(ui.querySelector('[aria-label="下移"]')).not.toBeNull();
    click(ui, "选项");
    await flush();
    expect(ui.querySelector('[role="menu"]')!.textContent).toContain("锁定");
    expect(ui.querySelector('[role="menu"]')!.textContent).toContain("删除");
  });

  it("未知块及不支持锁定的定义不提供编辑锁入口", async () => {
    const { ui, canvas } = await setup(
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1))),
      undefined,
      {
        tree: { v: 1, blocks: [...THREE.blocks, { id: "unknown", type: "plugin/unknown" }] },
        definitions: CORE_BLOCKS.map((definition) =>
          definition.name === "core/paragraph"
            ? { ...definition, supports: { ...definition.supports, lock: false } }
            : definition,
        ),
      },
    );
    click(ui, "选项");
    await flush();
    expect(ui.querySelector('[role="menu"]')!.textContent).not.toContain("锁定");
    click(ui, "选项");
    await flush();
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 9)),
    );
    await flush();
    click(ui, "选项");
    await flush();
    expect(ui.querySelector('[role="menu"]')!.textContent).not.toContain("锁定");
    expect(ui.querySelector('[aria-label="解锁"]')).toBeNull();
  });

  it("多选按每个选中块的有效锁隐藏组合、删除与移动", async () => {
    const { ui, canvas } = await setup((c) => {
      setBlockLock("b", { move: false, remove: true })(c.view.state, c.view.dispatch);
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 8)));
    });
    expect(ui.querySelector(`[aria-label="${__("GroupLayout.Group")}"]`)).toBeNull();
    expect(ui.querySelector('[aria-label="删除"]')).toBeNull();
    expect(ui.querySelector('[aria-label="上移"]')).not.toBeNull();
    setBlockLock("b", { move: true, remove: false })(canvas.view.state, canvas.view.dispatch);
    await flush();
    expect(ui.querySelector('[aria-label="上移"]')).toBeNull();
    expect(ui.querySelector('[aria-label="下移"]')).toBeNull();
    expect(ui.querySelector(`[aria-label="${__("GroupLayout.Group")}"]`)).not.toBeNull();
    expect(ui.querySelector('[aria-label="删除"]')).not.toBeNull();
  });

  it("锚在当前块上：类型、上移下移、选项", async () => {
    const { ui, canvas, said } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("标题");
    expect(ui.querySelector('[aria-label="标题，变换为"]')).not.toBeNull();
    click(ui, "下移");
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.id)).toEqual([
      "a",
      "c",
      "b",
    ]);
    expect(said).toContain("已下移");
    // 现在是最后一块：下移禁用
    expect(ui.querySelector<HTMLButtonElement>('[aria-label="下移"]')!.disabled).toBe(true);
  });

  it("变换菜单：标题变段落", async () => {
    const { ui, canvas } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    click(ui, "标题，变换为");
    await flush();
    const menu = ui.querySelector('[role="menu"]')!;
    const items = [...menu.querySelectorAll('[role="menuitemradio"]')].map((i) => i.textContent);
    expect(items).toEqual(["段落", "标题", "列表", "引用", "引文", "代码", __("Blocks.Columns"), __("Finite.Details")]);
    expect(menu.querySelector('[aria-checked="true"]')!.textContent).toBe("标题");
    expect(menu.textContent).toContain("包进");
    (menu.querySelector('[role="menuitemradio"]') as HTMLElement).dispatchEvent(
      new MouseEvent("click", { bubbles: true }),
    );
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[1]!.type).toBe("core/paragraph");
    expect(ui.querySelector('[role="menu"]')).toBeNull();
  });

  it("多选条：数量、组合、删除", async () => {
    const { ui, canvas } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 8))),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("已选 3 个区块");
    expect(toolbar.textContent).toContain("3 个区块");
    click(ui, __("GroupLayout.Group"));
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/group",
    ]);
  });

  it("创建同步样板：选中的区块换成引用块；脱离同步：换回原样板区块的副本", async () => {
    const original = THREE.blocks[0]!;
    const patterns = fakePatternService({
      categories: [{ name: "contact", label: "联系", termId: 5 }],
      nextId: 12,
      bodies: { 12: { v: 1, blocks: [{
        ...original,
        attrs: {
          ...original.attrs,
          metadata: { id: "original", bindings: { content: { source: "core/post-meta" } }, categories: ["contact"] },
          wpBindingDeclarations: { content: { source: "core/post-meta" } },
        },
        bindings: { text: { source: "core/post-meta", args: { key: "caption" } } },
      }, THREE.blocks[1]!] } },
    });
    const { ui, canvas, said, store, openEditor } = await setup(
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 5))),
      patterns,
    );
    const types = () => docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type);
    expect(ui.querySelector('[role="toolbar"]')!.getAttribute("aria-label")).toBe("已选 2 个区块");
    click(ui, "创建新样板");
    await flush();
    const dialog = document.querySelector('.npe-pdlg[role="dialog"]')!;
    expect(dialog.getAttribute("aria-label")).toBe("添加样板");
    expect(dialog.textContent).toContain("在多个位置同步此图案。");
    const sync = dialog.querySelector<HTMLInputElement>('input[role="switch"]')!;
    expect(sync.checked).toBe(true);
    expect(
      [...dialog.querySelectorAll(".npe-pdlg__actions button")].map((b) => b.textContent),
    ).toEqual(["取消", "添加"]);
    const submit = dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    // 名称必填
    submit.click();
    await flush();
    expect(submit.disabled).toBe(true);
    expect(patterns.created).toEqual([]);
    const name = [...dialog.querySelectorAll<HTMLInputElement>("input")].find(
      (input) => input.labels?.[0]?.textContent === "显示名称",
    )!;
    name.value = "页脚";
    name.dispatchEvent(new Event("input", { bubbles: true }));
    const category = dialog.querySelector<HTMLInputElement>('input[role="combobox"]')!;
    category.value = "联系";
    category.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    const contact = [...dialog.querySelectorAll<HTMLButtonElement>('[role="option"]')].find(
      (option) => option.textContent === "联系",
    )!;
    contact.click();
    await flush();
    expect(submit.disabled).toBe(false);
    submit.click();
    await flush();
    expect(patterns.created).toMatchObject([
      { title: "页脚", synced: true, categories: ["contact"], blocks: [{ id: "a" }, { id: "b" }] },
    ]);
    expect(types()).toEqual(["core/pattern-ref", "core/paragraph"]);
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs).toEqual({ ref: 12 });
    expect(said).toContain("已创建同步样板「页脚」");
    expect(document.querySelector('.npe-pdlg[role="dialog"]')).toBeNull();

    const sidebar = document.body.appendChild(document.createElement("div"));
    mounts.push(sidebar);
    const reference = canvas.view.state.doc.firstChild!;
    const panel = (panelStore = store) => render(<RelatedEditorContext.Provider value={openEditor}>
      <PatternRefPanel store={panelStore} node={reference} prefix="pattern-test" />
    </RelatedEditorContext.Provider>, sidebar);
    panel(); await flush();
    expect(sidebar.textContent).toContain("页脚");
    expect(sidebar.querySelector('input[type="number"]')).toBeNull();
    click(sidebar, __("Segments.EditOriginalPattern"));
    expect(openEditor).toHaveBeenCalledWith("/admin/content/pattern/12?editor=block", expect.any(HTMLElement));
    const loaded = patterns.loaded()!;
    const denied = { ...loaded, items: loaded.items.map(item => ({ ...item, canEdit: false })) };
    const deniedStore = { ...store, canvas: { ...canvas, patterns: { ...patterns, loaded: () => denied } } };
    panel(deniedStore); await flush();
    expect(sidebar.textContent).not.toContain(__("Segments.EditOriginalPattern"));
    render(null, sidebar);

    expect(ui.querySelector('[role="toolbar"]')!.getAttribute("aria-label")).toBe("同步样板");
    click(ui, __("Segments.EditOriginalPattern"));
    expect(openEditor).toHaveBeenCalledTimes(2);
    const openOptions = async (root: HTMLElement) => {
      click(root, __("MoreMenu.Options")); await flush();
      return [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
        item => item.textContent === __("Segments.Detach"),
      )!;
    };
    const detach = await openOptions(ui);
    expect(detach.getAttribute("aria-haspopup")).toBe("dialog");
    detach.focus();
    detach.click();
    await flush();
    expect(patterns.calls).not.toContain("read:12");
    const detachDialog = () => document.querySelector<HTMLElement>('.npe-pdlg[role="dialog"]')!;
    expect(detachDialog().getAttribute("aria-label")).toBe(__("Pattern.DetachTitle"));
    click(detachDialog(), __("Common.Cancel"));
    await flush();
    expect(patterns.calls).not.toContain("read:12");
    expect(document.activeElement).toBe(detach);
    expect(types()).toEqual(["core/pattern-ref", "core/paragraph"]);
    detach.click(); await flush();
    const read = vi.spyOn(patterns, "read");
    read.mockRejectedValueOnce(new Error("临时失败"));
    click(detachDialog(), __("Pattern.DetachConfirm")); await flush();
    expect(detachDialog().querySelector('[role="alert"]')?.textContent).toContain("临时失败");
    expect(types()).toEqual(["core/pattern-ref", "core/paragraph"]);
    const confirm = [...detachDialog().querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === __("Pattern.DetachConfirm"))!;
    let finishChangedSource!: (tree: BlockTree) => void;
    read.mockImplementationOnce(() => new Promise(resolve => { finishChangedSource = resolve; }));
    confirm.click(); await flush();
    patterns.refresh(12);
    finishChangedSource({ v: 1, blocks: THREE.blocks.slice(0, 2) }); await flush();
    expect(detachDialog().querySelector('[role="alert"]')).not.toBeNull();
    expect(types()).toEqual(["core/pattern-ref", "core/paragraph"]);
    confirm.click(); confirm.click(); await flush();
    expect(read).toHaveBeenCalledTimes(3);
    expect(patterns.calls).toContain("read:12");
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/paragraph", "core/heading", "core/paragraph"]);
    expect(blocks.map((b) => b.attrs?.text)).toEqual(["一", "二", "三"]);
    expect(blocks[0]!.bindings).toBeUndefined();
    expect(blocks[0]!.attrs?.metadata).toEqual({ categories: ["contact"] });
    expect(blocks[0]!.attrs?.wpBindingDeclarations).toBeUndefined();
    expect(said).toContain("已脱离同步，换成了 2 个区块");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(types()).toEqual(["core/pattern-ref", "core/paragraph"]);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks).toEqual(blocks);
    // 读回原文时换了引用，旧请求不能拆分新目标。
    let resolveLate!: (tree: BlockTree) => void;
    const lateService = fakePatternService({ items: [patternInfo({ name: "user/12", title: "页脚", id: 12, source: "user", canEdit: true })] });
    await lateService.list();
    const lateRead = vi.spyOn(lateService, "read").mockImplementation(() => new Promise(resolve => { resolveLate = resolve; }));
    const late = await setup(c => c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))), lateService,
      { tree: { v: 1, blocks: [{ id: "late-pattern", type: "core/pattern-ref", attrs: { ref: 12 } }] } });
    (await openOptions(late.ui)).click(); await flush();
    const lateDialog = document.querySelector<HTMLElement>('.npe-pdlg[role="dialog"]')!;
    click(lateDialog, __("Pattern.DetachConfirm")); await flush();
    expect(lateRead).toHaveBeenCalledTimes(1);
    late.canvas.view.dispatch(late.canvas.view.state.tr.setNodeAttribute(0, "ref", 13));
    await flush();
    resolveLate({ v: 1, blocks: THREE.blocks }); await flush();
    expect(late.canvas.view.state.doc.firstChild?.attrs.ref).toBe(13);
    expect(document.querySelector('.npe-pdlg[role="dialog"]')).toBeNull();
  });

  it("原子分隔符可变为栏目或详情、包进组，选项里能删除", async () => {
    const { ui, canvas } = await setup((c) => {
      const separator = c.codec.definitions.get("core/separator")!;
      const node = c.schema.nodes.core_separator!.create();
      c.view.dispatch(c.view.state.tr.insert(3, node));
      c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 3)));
      void separator;
    });
    expect(ui.querySelector('[role="toolbar"]')!.getAttribute("aria-label")).toBe("分隔符");
    click(ui, "分隔符，变换为");
    await flush();
    const menu = ui.querySelector('[role="menu"]')!;
    expect([...menu.querySelectorAll('[role="menuitemradio"]')].map((item) => item.textContent)).toEqual([
      __("Blocks.Columns"),
      __("Finite.Details"),
    ]);
    expect(menu.textContent).toContain(__("BlockPanel.WrapIn"));
    expect([...menu.querySelectorAll('[role="menuitem"]')].map((item) => item.textContent)).toEqual([
      __("Common.Group"),
    ]);
    click(ui, "分隔符，变换为");
    await flush();
    click(ui, "选项");
    await flush();
    const labels = [...ui.querySelectorAll('[role="menuitem"]')].map((item) => item.textContent);
    expect(labels.some((label) => label?.includes("创建副本"))).toBe(true);
    expect(labels.some((label) => label?.includes("在之前添加"))).toBe(true);
    expect(labels.some((label) => label?.includes("在之后添加"))).toBe(true);
    const remove = [...ui.querySelectorAll('[role="menuitem"]')].find((i) =>
      i.textContent?.includes("删除"),
    ) as HTMLElement;
    remove.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
    ]);
  });
});
