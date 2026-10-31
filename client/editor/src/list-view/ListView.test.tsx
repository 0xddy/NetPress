import { options, render } from "preact";
import { act } from "preact/test-utils";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, beforeAll, describe, expect, it } from "vitest";
import { ListViewPanel } from "../app/secondary/ListViewPanel";
import { AppContext, type AppServices } from "../app/services";
import { createUiStore } from "../app/ui";
import { createCanvas, type Canvas } from "../canvas/create";
import { blockMarksKey } from "../canvas/decorations";
import type { PatternService } from "../patterns/service";
import { fakePatternService, PATTERN_REF_DEFINITION } from "../patterns/testing";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore, type EditorStore } from "../ui/store";
import { DocumentOutline } from "./DocumentOutline";
import { ListView } from "./ListView";

// 测试里让渲染与副作用同步跑，省得到处 await
beforeAll(() => {
  options.debounceRendering = (cb) => cb();
  options.requestAnimationFrame = (cb) => cb();
});

const SAMPLE = {
  v: 1,
  blocks: [
    { id: "aaaaaaaaaaaaaaaaaaaaaa", type: "core/heading", attrs: { text: "题目", level: 2 } },
    { id: "bbbbbbbbbbbbbbbbbbbbbb", type: "core/paragraph", attrs: { text: "第一段" } },
    { id: "cccccccccccccccccccccc", type: "core/paragraph", attrs: { text: "第二段" } },
    {
      id: "dddddddddddddddddddddd",
      type: "core/group",
      children: [
        { id: "eeeeeeeeeeeeeeeeeeeeee", type: "core/paragraph", attrs: { text: "组里一段" } },
        { id: "ffffffffffffffffffffff", type: "core/paragraph", attrs: { text: "组里两段" } },
      ],
    },
  ],
};

interface Harness {
  readonly host: HTMLElement;
  readonly panel: HTMLElement;
  readonly canvas: Canvas;
  readonly store: EditorStore;
  readonly closed: string[];
  readonly said: string[];
}

let open: Harness | null = null;

function mount(tree: unknown = SAMPLE, outline = false, patterns?: PatternService): Harness {
  const host = document.createElement("div");
  const panel = document.createElement("div");
  document.body.append(host, panel);
  let notify = (): void => {};
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS, PATTERN_REF_DEFINITION],
    patterns,
    tree: tree as never,
    onTransaction: () => notify(),
  });
  const store = createStore(canvas, null);
  notify = store.notify;
  const closed: string[] = [];
  const said: string[] = [];
  render(
    outline ? (
      <DocumentOutline store={store} />
    ) : (
      <ListView
        store={store}
        onClose={() => closed.push("close")}
        announce={(text) => said.push(text)}
      />
    ),
    panel,
  );
  open = { host, panel, canvas, store, closed, said };
  return open;
}

afterEach(() => {
  if (!open) return;
  render(null, open.panel);
  open.canvas.destroy();
  open.host.remove();
  open.panel.remove();
  open = null;
});

function rows(h: Harness): HTMLElement[] {
  return [...h.panel.querySelectorAll<HTMLElement>('[role="row"][data-row]')];
}

function tree(h: Harness): HTMLElement {
  return h.panel.querySelector<HTMLElement>('[role="treegrid"]')!;
}

function labels(h: Harness): string[] {
  return rows(h).map((row) => row.querySelector(".npe-lv__title")!.textContent ?? "");
}

function selectedRow(h: Harness): string | null {
  return h.panel.querySelector<HTMLElement>('tr[aria-selected="true"]')?.dataset.row ?? null;
}

/** 画布里选中的区块的文字。 */
function selectedText(h: Harness): string {
  const selection = h.canvas.view.state.selection;
  return selection instanceof NodeSelection
    ? selection.node.textContent
    : selection.$from.parent.textContent;
}

function click(element: Element, init: MouseEventInit = {}): void {
  element.dispatchEvent(new MouseEvent("click", { bubbles: true, ...init }));
}

function press(element: Element, key: string): void {
  element.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true }));
}

function button(row: HTMLElement): HTMLElement {
  return row.querySelector<HTMLElement>(".npe-lv__button")!;
}

describe("列表视图", () => {
  it("一行一个区块，容器缺省收起，名字照 WordPress", () => {
    const h = mount();
    expect(labels(h)).toEqual(["题目", "段落", "段落", "组"]);
    const group = rows(h)[3]!;
    expect(group.getAttribute("aria-expanded")).toBe("false");
    expect(group.getAttribute("aria-level")).toBe("1");
    expect(group.getAttribute("aria-posinset")).toBe("4");
    expect(group.getAttribute("aria-setsize")).toBe("4");
    expect(h.panel.querySelector('[aria-label="添加区块"]')).toBeNull();
  });

  it("新外壳串起悬停高亮、创建同步样板与末尾快速插入", async () => {
    const patterns = fakePatternService();
    const h = mount(SAMPLE, false, patterns);
    const ui = createUiStore({ secondary: "listView" });
    const app = {
      store: h.store,
      ui,
      announce: (text: string) => {
        h.said.push(text);
      },
    } as AppServices;
    render(
      <AppContext.Provider value={app}>
        <ListViewPanel onClose={() => h.closed.push("close")} />
      </AppContext.Provider>,
      h.panel,
    );
    const view = h.canvas.view;
    const original = view.state;
    const row = rows(h)[1]!;
    row.dispatchEvent(new MouseEvent("mouseenter"));
    expect(blockMarksKey.getState(view.state)?.highlight).toBe(original.doc.child(0).nodeSize);
    expect(view.dom.querySelector(".npe-highlighted")?.textContent).toBe("第一段");
    expect(view.state.selection.eq(original.selection)).toBe(true);
    expect(view.state.doc).toBe(original.doc);
    row.dispatchEvent(new MouseEvent("mouseleave"));
    expect(blockMarksKey.getState(view.state)?.highlight).toBeNull();

    click(row.querySelector('[aria-haspopup="true"]')!);
    const create = [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "创建新样板",
    )!;
    click(create);
    const dialog = document.querySelector('.npe-pdlg[role="dialog"]')!;
    const name = [...dialog.querySelectorAll<HTMLInputElement>("input")].find(
      (input) => input.labels?.[0]?.textContent === "显示名称",
    )!;
    name.value = "列表样板";
    name.dispatchEvent(new Event("input", { bubbles: true }));
    view.dispatch(view.state.tr.setSelection(TextSelection.atStart(view.state.doc)));
    const tabs = [...h.panel.querySelectorAll<HTMLElement>('[role="tab"]')];
    row.dispatchEvent(new MouseEvent("mouseenter"));
    click(tabs.find((tab) => tab.textContent === "大纲")!);
    expect(blockMarksKey.getState(view.state)?.highlight).toBeNull();
    expect(document.querySelector('.npe-pdlg[role="dialog"]')).toBe(dialog);
    expect(name.value).toBe("列表样板");
    dialog
      .querySelector("form")!
      .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(patterns.created[0]?.blocks[0]?.attrs?.text).toBe("第一段");
    expect(document.querySelector('.npe-pdlg[role="dialog"]')).toBeNull();
    click(tabs.find((tab) => tab.textContent === "列表显示")!);
    expect(rows(h)[1]!.classList.contains("is-synced")).toBe(true);

    const append = h.panel.querySelector<HTMLElement>('[aria-label="添加区块"]')!;
    const beforeInsert = view.state.doc;
    click(append);
    expect(view.state.doc).toBe(beforeInsert);
    expect(append.getAttribute("aria-expanded")).toBe("true");
    click(document.querySelector('.npe-quick [data-key="core/paragraph"]')!);
    expect(view.state.doc.childCount).toBe(beforeInsert.childCount + 1);
    expect(h.canvas.getTree().blocks.at(-1)?.type).toBe("core/paragraph");
    expect(document.querySelector(".npe-quick")).toBeNull();

    await act(() => click(append));
    press(document.querySelector(".npe-quick input")!, "Escape");
    expect(document.querySelector(".npe-quick")).toBeNull();
    expect(document.activeElement).toBe(append);
    click(append);
    click(document.querySelector(".npe-quick__browse")!);
    expect(ui.get().secondary).toBe("inserter");
    expect(ui.get().insertAt).toBe(view.state.doc.content.size);
    expect(document.querySelector(".npe-quick")).toBeNull();
  });

  it("点展开箭头列出孩子，再点收起", () => {
    const h = mount();
    const expander = () => rows(h)[3]!.querySelector(".npe-lv__expander")!;
    click(expander());
    expect(labels(h)).toEqual(["题目", "段落", "段落", "组", "段落", "段落"]);
    expect(rows(h)[4]!.getAttribute("aria-level")).toBe("2");
    click(expander());
    expect(rows(h)).toHaveLength(4);
  });

  it("点一行选中画布里的区块", () => {
    const h = mount();
    click(button(rows(h)[2]!));
    expect(selectedText(h)).toBe("第二段");
    expect(selectedRow(h)).toBe("2");
    expect(h.said.at(-1)).toBe("已选中 段落");
  });

  it("Shift 点第二行连选一段顶层区块", () => {
    const h = mount();
    click(button(rows(h)[0]!));
    click(button(rows(h)[2]!), { shiftKey: true });
    expect(rows(h).filter((row) => row.getAttribute("aria-selected") === "true")).toHaveLength(3);
    expect(h.said.at(-1)).toBe("已选中 3 个区块");
  });

  it("↑↓ Home End 走，→← 展开收起，回车把焦点交给画布", () => {
    const h = mount();
    press(tree(h), "ArrowDown");
    press(tree(h), "ArrowDown");
    expect(document.activeElement).toBe(button(rows(h)[2]!));
    press(tree(h), "End");
    expect(document.activeElement).toBe(button(rows(h)[3]!));
    press(tree(h), "ArrowRight");
    expect(rows(h)).toHaveLength(6);
    press(tree(h), "ArrowLeft");
    expect(rows(h)).toHaveLength(4);
    press(tree(h), "Home");
    press(tree(h), "Enter");
    expect(selectedText(h)).toBe("题目");
  });

  it("画布里选中嵌套的区块：自动展开祖先并选中那一行", () => {
    const h = mount();
    const view = h.canvas.view;
    const doc = view.state.doc;
    const group = doc.child(3);
    const inner = 0 + doc.child(0).nodeSize + doc.child(1).nodeSize + doc.child(2).nodeSize + 1;
    expect(group.childCount).toBe(2);
    view.dispatch(view.state.tr.setSelection(TextSelection.create(doc, inner + 1)));
    expect(labels(h)).toHaveLength(6);
    expect(selectedRow(h)).toBe("4");
  });

  it("行上的 ⋮ 菜单删掉那一块", () => {
    const h = mount();
    click(rows(h)[1]!.querySelector('[aria-label="选项"]')!);
    const labels = [...document.querySelectorAll('[role="menuitem"]')].map(
      (item) => item.textContent,
    );
    expect(labels).toContain("创建副本");
    expect(labels).toContain("在之前添加");
    expect(labels).toContain("在之后添加");
    const remove = [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')].find((item) =>
      item.textContent?.includes("删除"),
    )!;
    click(remove);
    expect(h.canvas.getTree().blocks.map((block) => block.attrs?.text)).toEqual([
      "题目",
      "第二段",
      undefined,
    ]);
    expect(h.said.at(-1)).toBe("已删除段落");
  });

  it("Esc 关掉", () => {
    const h = mount();
    press(tree(h), "Escape");
    expect(h.closed).toEqual(["close"]);
  });

  it("长文只渲染看得见的那些行", () => {
    const blocks = Array.from({ length: 420 }, (_unused, i) => ({
      id: `${i}`.padStart(22, "0"),
      type: "core/paragraph",
      attrs: { text: `第 ${i} 段` },
    }));
    const h = mount({ v: 1, blocks });
    expect(rows(h).length).toBeLessThan(120);
    expect(h.panel.querySelectorAll('tr[aria-hidden="true"]').length).toBeGreaterThan(0);
  });
});

describe("大纲", () => {
  it("三个数与标题大纲，点一项选中画布里的标题", () => {
    const h = mount(
      {
        v: 1,
        blocks: [
          { id: "aaaaaaaaaaaaaaaaaaaaaa", type: "core/heading", attrs: { text: "一", level: 2 } },
          { id: "bbbbbbbbbbbbbbbbbbbbbb", type: "core/paragraph", attrs: { text: "正文" } },
          { id: "cccccccccccccccccccccc", type: "core/heading", attrs: { text: "二", level: 4 } },
        ],
      },
      true,
    );
    const stats = [...h.panel.querySelectorAll(".npe-lvo__stat")].map((row) => row.textContent);
    expect(stats[0]).toContain("字符数：");
    expect(stats[1]).toContain("字数：");
    expect(stats[2]).toContain("阅读时间：");
    expect(stats[2]).toContain("< 1 分钟");
    const items = [...h.panel.querySelectorAll<HTMLElement>(".npe-lvo__item")];
    expect(items.map((item) => item.dataset.level)).toEqual(["2", "4"]);
    expect(items[1]!.className).toContain("is-invalid");
    expect(items[1]!.textContent).toContain("错误的标题级别");
    click(items[1]!.querySelector(".npe-lvo__button")!);
    expect(selectedText(h)).toBe("二");
  });
});
