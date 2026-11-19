import { options, render } from "preact";
import { act } from "preact/test-utils";
import { splitBlock } from "prosemirror-commands";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { enterDesignEditing, exitDesignEditing } from "../canvas/editing-mode";
import { redo, undo } from "prosemirror-history";
import { afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { ListViewPanel } from "../app/secondary/ListViewPanel";
import { AppContext, type AppServices } from "../app/services";
import { createUiStore } from "../app/ui";
import { createCanvas, type Canvas } from "../canvas/create";
import { blockMarksKey } from "../canvas/decorations";
import { canvasPreferences, setCanvasPreferences } from "../canvas/preferences";
import { blockRange } from "../canvas/blocks";
import { SiblingSelection } from "../canvas/block-selection";
import type { MountContext } from "../context";
import { nullMediaService, type MediaService } from "../media/service";
import type { PatternService } from "../patterns/service";
import { fakePatternService, PATTERN_REF_DEFINITION } from "../patterns/testing";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { createStore, type EditorStore } from "../ui/store";
import { DocumentOutline } from "./DocumentOutline";
import { ListView } from "./ListView";
import type { ListDocuments } from "./documents";
import { parseBlockClipboard } from "../serialize/clipboard";
import { findById } from "../serialize/ids";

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
  readonly lockRequests: string[];
}

let open: Harness | null = null;

function mount(
  tree: unknown = SAMPLE,
  outline = false,
  patterns?: PatternService,
  definitions: readonly BlockDefinition[] = [...CORE_BLOCKS, PATTERN_REF_DEFINITION],
  media: MediaService = nullMediaService,
): Harness {
  const host = document.createElement("div");
  const panel = document.createElement("div");
  document.body.append(host, panel);
  let notify = (): void => {};
  const canvas = createCanvas(host, {
    definitions,
    patterns,
    media,
    tree: tree as never,
    onTransaction: () => notify(),
  });
  const store = createStore(canvas, null, media);
  notify = store.notify;
  const closed: string[] = [];
  const said: string[] = [];
  const lockRequests: string[] = [];
  render(
    outline ? (
      <DocumentOutline store={store} />
    ) : (
      <ListView
        store={store}
        onClose={() => closed.push("close")}
        announce={(text) => said.push(text)}
        onLockBlock={(id) => lockRequests.push(id)}
      />
    ),
    panel,
  );
  open = { host, panel, canvas, store, closed, said, lockRequests };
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

function press(element: Element, key: string, init: KeyboardEventInit = {}): void {
  element.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true, ...init }));
}

it("重命名快捷键使用列表光标所在行，另一行的菜单保留画布选区", () => {
  const h = mount();
  const requested: string[] = [];
  render(<ListView store={h.store} onRenameBlock={(id) => requested.push(id)} />, h.panel);
  click(button(rows(h)[0]!));
  press(tree(h), "ArrowDown");
  expect(selectedText(h)).toBe("题目");
  tree(h).dispatchEvent(
    new KeyboardEvent("keydown", {
      key: "r",
      code: "KeyR",
      ctrlKey: true,
      altKey: true,
      bubbles: true,
    }),
  );
  expect(requested).toEqual(["bbbbbbbbbbbbbbbbbbbbbb"]);
  expect(selectedText(h)).toBe("第一段");

  const otherMenu = rows(h)[2]!.querySelector<HTMLElement>('[aria-label="选项"]')!;
  otherMenu.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
  click(otherMenu);
  expect(selectedText(h)).toBe("第一段");
  const rename = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
    (item) => item.textContent?.startsWith("重命名"),
  )!;
  click(rename);
  expect(requested.at(-1)).toBe("cccccccccccccccccccccc");
  expect(document.body.contains(rename)).toBe(true);
});

function button(row: HTMLElement): HTMLElement {
  return row.querySelector<HTMLElement>(".npe-lv__button")!;
}

function toggleMenu(row: HTMLElement): void {
  click(row.querySelector('[aria-label="选项"]')!);
}

function menuItems(row: HTMLElement): Map<string, HTMLButtonElement> {
  toggleMenu(row);
  return new Map(
    [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].map((item) => [
      item.querySelector(".npe-c-menu__text > span")?.textContent ?? "",
      item,
    ]),
  );
}

/** jsdom 没有 ClipboardEvent 构造函数，用会冒泡的 DOM 事件和剪贴板数据走原生监听。 */
function clipboardEvent(
  target: HTMLElement,
  type: "copy" | "cut" | "paste",
  data: Record<string, string> = {},
  files: readonly File[] = [],
): ClipboardEvent {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.defineProperty(event, "clipboardData", {
    value: {
      files,
      getData: (format: string) => data[format] ?? "",
      setData: (format: string, value: string) => { data[format] = value; },
    },
  });
  target.dispatchEvent(event);
  return event as ClipboardEvent;
}

function mountTemplateList() {
  const h = mount({ v: 1, blocks: [
    { id: "header", type: "core/template-part", attrs: { slug: "header" } },
    { id: "body", type: "core/paragraph", attrs: { text: "模板正文" } },
  ] }, false, undefined, [...CORE_BLOCKS, {
    name: "core/template-part", title: "模板部件", category: "theme", icon: "layout",
    content: { kind: "none" }, attributes: { slug: { type: "string" } },
  }]);
  const context: MountContext = {
    apiBase: "/tenant/api/v1",
    csrf: { header: "X-Csrf", token: "test-token" },
    user: { id: 1, name: "作者", capabilities: [] },
    locale: "zh-CN",
    page: { url: "/admin/template", title: "编辑模板", pluginId: "netpress" },
  };
  const partHost = document.createElement("div");
  h.host.append(partHost);
  let notify = (): void => {};
  const part = createCanvas(partHost, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [
      { id: "intro", type: "core/paragraph", attrs: { text: "页眉第一段" } },
      { id: "links", type: "core/paragraph", attrs: { text: "页眉第二段" } },
    ] },
    onTransaction: () => notify(),
  });
  const partStore = createStore(part, context);
  let active: string | null = null;
  const activate = vi.fn<ListDocuments["activate"]>((reference) => {
    active = reference?.key ?? null;
    refresh();
    return true;
  });
  const refresh = () => {
    const documents: ListDocuments = {
      root: h.store, active, activate,
      parts: new Map([["header", "页眉"]]),
      getPart: (name) => name === "header" ? partStore : undefined,
      loadPart: () => {},
      focusCanvas: (store) => store.canvas.view.focus(),
      transfer: () => false,
    };
    render(<ListView store={active === null ? h.store : partStore} documents={documents} />, h.panel);
  };
  notify = () => {
    partStore.notify();
    refresh();
  };
  refresh();
  const row = (id: string) => rows(h).find((item) => item.dataset.blockId === id)!;
  const item = (id: string) => button(row(id));
  const picked = () => rows(h).filter((item) => item.getAttribute("aria-selected") === "true")
    .map((item) => item.dataset.blockId);
  click(row("header").querySelector(".npe-lv__expander")!);
  const close = () => {
    render(null, h.panel);
    part.destroy();
  };
  return { ...h, part, item, picked, activate, close };
}

describe("列表视图", () => {
  it("在文档概览对列表项使用前后插入快捷键，新项接收列表焦点并能撤销", () => {
    const h = mount({ v: 1, blocks: [
      SAMPLE.blocks[1],
      { id: "sequence", type: "core/list", children: [
        { id: "item-one", type: "core/list-item", attrs: { text: "第一项" } },
        { id: "item-two", type: "core/list-item", attrs: { text: "第二项" } },
      ] },
    ] });
    click(button(rows(h)[0]!));
    click(rows(h)[1]!.querySelector(".npe-lv__expander")!);
    const item = button(rows(h)[3]!);
    item.focus();
    press(item, "t", { code: "KeyT", ctrlKey: true, altKey: true, cancelable: true });
    const list = h.canvas.getTree().blocks[1]!;
    expect(list.children?.map(b => [b.type, b.attrs?.text ?? ""])).toEqual([
      ["core/list-item", "第一项"], ["core/list-item", ""], ["core/list-item", "第二项"],
    ]);
    expect(document.activeElement?.closest("[data-block-id]")?.getAttribute("data-block-id"))
      .toBe(list.children?.[1]?.id);
    expect(undo(h.canvas.view.state, h.canvas.view.dispatch)).toBe(true);
    expect(h.canvas.getTree().blocks[1]?.children).toHaveLength(2);
  });

  it("从模板正文 Shift 移到页眉子行时，焦点随按键移动，选区提升到根模板", () => {
    const h = mountTemplateList();
    try {
      h.item("body").focus();
      click(h.item("body"));
      expect(h.picked()).toEqual(["body"]);

      press(h.item("body"), "ArrowUp", { shiftKey: true });
      expect(document.activeElement).toBe(h.item("links"));
      expect(h.picked()).toEqual(["header", "body"]);

      press(h.item("links"), "ArrowDown", { shiftKey: true });
      expect(document.activeElement).toBe(h.item("body"));
      expect(h.picked()).toEqual(["body"]);
      expect(h.activate).not.toHaveBeenCalled();
    } finally {
      h.close();
    }
  });

  it("根模板 Shift 选择提升到部件引用，键盘聚焦页眉后剪贴板只操作页眉行", () => {
    const h = mountTemplateList();
    try {
      const rootDoc = h.canvas.view.state.doc;
      const partDoc = h.part.view.state.doc;
      click(h.item("body"));
      click(h.item("links"), { shiftKey: true });
      expect(h.picked()).toEqual(["header", "body"]);
      expect(h.canvas.view.state.selection).toBeInstanceOf(SiblingSelection);
      expect(h.part.view.state.doc).toBe(partDoc);

      h.item("header").focus();
      const rangeClipboard: Record<string, string> = {};
      expect(clipboardEvent(h.item("header"), "copy", rangeClipboard).defaultPrevented).toBe(true);
      expect(parseBlockClipboard(rangeClipboard["text/plain"]!)?.blocks.map((block) => block.id))
        .toEqual(["header", "body"]);

      h.item("body").focus();
      press(h.item("body"), "ArrowUp");
      expect(document.activeElement).toBe(h.item("links"));
      expect(h.picked()).toEqual(["header", "body"]);
      const clipboard: Record<string, string> = {};
      expect(clipboardEvent(h.item("links"), "copy", clipboard).defaultPrevented).toBe(true);
      expect(parseBlockClipboard(clipboard["text/plain"]!)?.blocks).toMatchObject([
        { id: "links", attrs: { text: "页眉第二段" } },
      ]);
      expect(h.part.view.state.doc).toBe(partDoc);

      const cut: Record<string, string> = {};
      expect(clipboardEvent(h.item("links"), "cut", cut).defaultPrevented).toBe(true);
      expect(parseBlockClipboard(cut["text/plain"]!)?.blocks).toEqual(
        parseBlockClipboard(clipboard["text/plain"]!)?.blocks,
      );
      expect(h.part.getTree().blocks.map((block) => block.id)).toEqual(["intro"]);
      expect(document.activeElement).toBe(h.item("intro"));
      expect(clipboardEvent(h.item("intro"), "paste", cut).defaultPrevented).toBe(true);
      const [pasted] = h.part.getTree().blocks;
      expect(h.part.getTree().blocks).toMatchObject([{ attrs: { text: "页眉第二段" } }]);
      expect(pasted!.id).not.toBe("links");
      expect(document.activeElement).toBe(h.item(pasted!.id));
      expect(h.canvas.view.state.doc).toBe(rootDoc);
      expect(h.picked()).toEqual(["header", "body"]);
      expect(h.activate).not.toHaveBeenCalled();
    } finally {
      h.close();
    }
  });

  it("插入快捷键在焦点所属页眉内执行，切换可编辑画布并保留模板正文", () => {
    const h = mountTemplateList();
    try {
      click(h.item("body"));
      const rootDoc = h.canvas.view.state.doc;
      const selected = h.canvas.view.state.selection;
      const original = h.part.view.state.doc;
      const insert = () => {
        const item = h.item("intro");
        item.focus();
        press(item, "y", { code: "KeyY", ctrlKey: true, altKey: true, cancelable: true });
      };
      h.part.view.setProps({ editable: () => false });
      insert();
      expect(h.activate).not.toHaveBeenCalled();
      expect(h.part.view.state.doc).toBe(original);

      h.part.view.setProps({ editable: () => true });
      insert();
      const [intro, added, links] = h.part.getTree().blocks;
      expect([intro?.id, added?.type, links?.id]).toEqual(["intro", "core/paragraph", "links"]);
      expect(h.activate).toHaveBeenCalledOnce();
      expect(document.activeElement).toBe(h.item(added!.id));
      expect(h.picked()).toEqual([added!.id]);
      expect(h.canvas.view.state.doc).toBe(rootDoc);
      expect(h.canvas.view.state.selection.eq(selected)).toBe(true);
      press(h.item(added!.id), "z", { code: "KeyZ", ctrlKey: true, cancelable: true });
      expect(h.part.view.state.doc.eq(original)).toBe(true);
      expect(h.canvas.view.state.doc).toBe(rootDoc);
    } finally {
      h.close();
    }
  });

  it("原生粘贴将 WordPress 注释转换到焦点所属部件，忽略焦点或部件正文变化后的响应", async () => {
    const h = mountTemplateList();
    const pending: ((response: Response) => void)[] = [];
    const request = vi.spyOn(globalThis, "fetch").mockImplementation(
      () => new Promise<Response>((resolve) => pending.push(resolve)),
    );
    const markup = "<!-- wp:paragraph --><p>外部段落</p><!-- /wp:paragraph -->";
    const resolvePaste = (index: number) => act(async () => {
      pending[index]!(Response.json({ v: 1, blocks: [
        { id: "external", type: "core/paragraph", attrs: { text: "外部段落" } },
      ] }));
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    try {
      const rootDoc = h.canvas.view.state.doc;
      const originalPart = h.part.view.state.doc;
      const intro = h.item("intro");
      intro.focus();
      expect(clipboardEvent(intro, "paste", { "text/plain": markup }).defaultPrevented).toBe(true);
      expect(request).toHaveBeenCalledTimes(1);
      press(intro, "End");
      expect(document.activeElement).toBe(h.item("body"));
      await resolvePaste(0);
      expect(h.part.view.state.doc).toBe(originalPart);

      intro.focus();
      expect(clipboardEvent(intro, "paste", { "text/plain": markup }).defaultPrevented).toBe(true);
      expect(request).toHaveBeenCalledTimes(2);
      const view = h.part.view;
      view.dispatch(view.state.tr.insertText("已编辑", 1));
      const editedPart = view.state.doc;
      expect(document.activeElement).toBe(intro);
      await resolvePaste(1);
      expect(view.state.doc).toBe(editedPart);

      expect(clipboardEvent(intro, "paste", {
        "text/html": markup, "text/plain": "外部段落",
      }).defaultPrevented).toBe(true);
      expect(request).toHaveBeenCalledTimes(3);
      expect(request).toHaveBeenLastCalledWith("/tenant/api/v1/blocks/clipboard", expect.objectContaining({
        method: "POST", body: JSON.stringify({ markup }),
        headers: expect.objectContaining({ "X-Csrf": "test-token" }),
      }));
      await resolvePaste(2);
      const pasted = h.part.getTree().blocks[0]!;
      expect(pasted).toMatchObject({ type: "core/paragraph", attrs: { text: "外部段落" } });
      expect(pasted.id).not.toBe("external");
      expect(h.part.getTree().blocks[1]?.id).toBe("links");
      expect(document.activeElement).toBe(h.item(pasted.id));
      expect(h.canvas.view.state.doc).toBe(rootDoc);
      expect(h.activate).not.toHaveBeenCalled();
    } finally {
      request.mockRestore();
      h.close();
    }
  });

  it("列表原生粘贴把文本追加到容器，用网页图文替换多选并保留删除锁", () => {
    const locked = { id: "locked", type: "core/paragraph", attrs: { text: "锁定段落", lock: { remove: true } } };
    const upload = vi.fn<MediaService["upload"]>(() => Promise.reject(new Error("意外上传")));
    const h = mount({ v: 1, blocks: [...SAMPLE.blocks, locked] }, false, undefined, undefined, {
      ...nullMediaService, canUpload: true, upload,
    });
    const heading = h.canvas.getTree().blocks[0]!;
    const item = (id: string) => button(rows(h).find((row) => row.dataset.blockId === id)!);
    const group = item("dddddddddddddddddddddd");
    group.focus();
    expect(clipboardEvent(group, "paste", {
      "text/plain": "第一行 < 标签 & 值\r\n换行\r\n\r\n另起一段",
    }).defaultPrevented).toBe(true);
    const pastedGroup = h.canvas.getTree().blocks[3]!;
    expect(pastedGroup).toMatchObject({
      id: "dddddddddddddddddddddd", type: "core/group", children: [
        ...SAMPLE.blocks[3]!.children!,
        { type: "core/paragraph", attrs: { text: "第一行 &lt; 标签 &amp; 值<br>换行" } },
        { type: "core/paragraph", attrs: { text: "另起一段" } },
      ],
    });
    expect(document.activeElement).toBe(item(pastedGroup.children![2]!.id));

    const first = item("bbbbbbbbbbbbbbbbbbbbbb");
    const second = item("cccccccccccccccccccccc");
    click(first);
    second.focus();
    click(second, { shiftKey: true });
    expect(h.canvas.view.state.selection).toBeInstanceOf(SiblingSelection);
    const files = [new File(["位图"], "clipboard.png", { type: "image/png" })];
    // 浏览器复制网页多图时还可能给一张位图，粘贴应保留 HTML 中的图文及地址。
    expect(clipboardEvent(second, "paste", {
      "text/html": '<p><strong>网页正文</strong></p><p><img src="/first.png" alt="图一"><img src="/second.png" alt="图二"></p>',
      "text/plain": "纯文本副本",
    }, files).defaultPrevented).toBe(true);
    const blocks = h.canvas.getTree().blocks;
    expect(blocks).toMatchObject([
      heading,
      { type: "core/paragraph", attrs: { text: "<strong>网页正文</strong>" } },
      { type: "core/image", attrs: { src: "/first.png", alt: "图一" } },
      { type: "core/image", attrs: { src: "/second.png", alt: "图二" } },
      pastedGroup,
      locked,
    ]);
    expect(document.activeElement).toBe(item(blocks[1]!.id));
    expect(upload).not.toHaveBeenCalled();

    const protectedItem = item(locked.id);
    protectedItem.focus();
    const protectedDoc = h.canvas.view.state.doc;
    expect(clipboardEvent(protectedItem, "paste", { "text/plain": "替换内容" }).defaultPrevented).toBe(true);
    expect(clipboardEvent(protectedItem, "paste", {}, files).defaultPrevented).toBe(true);
    expect(h.canvas.view.state.doc).toBe(protectedDoc);
    expect(document.activeElement).toBe(protectedItem);
    expect(upload).not.toHaveBeenCalled();
  });

  it("列表原生粘贴区分独占网址、文字链接和文件，并保留焦点与撤销", async () => {
    const pageUrl = "https://example.test/reference";
    const articleUrl = "https://example.test/reference.html";
    const pdfUrl = "https://example.test/reference.pdf";
    const pdf = new File(["%PDF-1.7"], "reference.pdf", { type: "application/pdf" });
    const upload = vi.fn<MediaService["upload"]>().mockResolvedValue({
      id: 42, url: "/media/reference.pdf", mimeType: pdf.type, title: "参考手册", alt: "", fileName: pdf.name,
    });
    const h = mount(SAMPLE, false, undefined, undefined, { ...nullMediaService, canUpload: true, upload });
    const original = h.canvas.getTree();
    const destination = () => button(rows(h)[1]!);
    click(destination());
    destination().focus();

    const cases: readonly { data: Record<string, string>; url: string; embed: boolean; label?: string }[] = [
      { data: { "text/plain": pageUrl }, url: pageUrl, embed: true },
      { data: { "text/plain": articleUrl }, url: articleUrl, embed: true },
      { data: { "text/html": `<p><a href="${pageUrl}">${pageUrl}</a></p>`, "text/plain": pageUrl }, url: pageUrl, embed: true },
      {
        data: { "text/html": `<p><a href="${pageUrl}">参考手册</a></p>`, "text/plain": "参考手册" },
        url: pageUrl, embed: false, label: "参考手册",
      },
      { data: { "text/plain": "http://example.test/reference" }, url: "http://example.test/reference", embed: false },
      { data: { "text/plain": pdfUrl }, url: pdfUrl, embed: false },
    ];
    for (const { data, url, embed, label = url } of cases) {
      expect(clipboardEvent(destination(), "paste", data).defaultPrevented).toBe(true);
      const expected = embed
        ? { type: "core/embed", attrs: { url } }
        : { type: "core/paragraph", attrs: { text: `<a href="${url}">${label}</a>` } };
      expect(h.canvas.getTree().blocks).toMatchObject([original.blocks[0], expected, ...original.blocks.slice(2)]);
      if (!embed) expect(h.host.querySelector("p a")?.getAttribute("href")).toBe(url);
      expect(document.activeElement).toBe(destination());

      const undoPaste = new KeyboardEvent("keydown", { key: "z", code: "KeyZ", ctrlKey: true, bubbles: true, cancelable: true });
      destination().dispatchEvent(undoPaste);
      expect(undoPaste.defaultPrevented).toBe(true);
      expect(h.canvas.getTree()).toEqual(original);
      expect(document.activeElement).toBe(destination());
    }

    // 同一次粘贴同时提供网页链接和 PDF 时，只插入并上传 PDF。
    await act(() => {
      expect(clipboardEvent(destination(), "paste", {
        "text/html": `<p><a href="${articleUrl}">${articleUrl}</a></p>`, "text/plain": articleUrl,
      }, [pdf]).defaultPrevented).toBe(true);
    });
    expect(upload.mock.calls).toEqual([[pdf]]);
    expect(h.canvas.getTree().blocks).toMatchObject([
      original.blocks[0],
      { type: "core/file", attrs: { media: 42, href: "/media/reference.pdf" } },
      ...original.blocks.slice(2),
    ]);
    expect(document.activeElement).toBe(destination());
  });

  it("导航列表的原生剪贴板保留嵌套菜单，把目标链接转为子菜单，并遵守锁和焦点", () => {
    const source = {
      id: "source",
      type: "core/navigation-submenu",
      attrs: { label: "<em>资源</em>", url: "/resources" },
      children: [
        {
          id: "child-menu",
          type: "core/navigation-submenu",
          attrs: { label: "文档", url: "/docs" },
          children: [
            { id: "child-link", type: "core/navigation-link", attrs: { label: "指南", url: "/guide" } },
          ],
        },
      ],
    };
    const target = {
      id: "target",
      type: "core/navigation-link",
      attrs: { label: "<strong>帮助</strong>", url: "/help", opensInNewTab: true },
    };
    const locked = {
      id: "locked",
      type: "core/navigation-link",
      attrs: { label: "锁定链接", url: "/locked", lock: { remove: true } },
    };
    const h = mount({ v: 1, blocks: [
      { id: "nav", type: "core/navigation", children: [source, target, locked] },
      { id: "outside", type: "core/paragraph", attrs: { text: "导航外" } },
    ] });
    const view = h.canvas.view;
    const row = (id: string) => rows(h).find((item) => item.dataset.blockId === id)!;
    const focusRow = (id: string) => {
      const element = button(row(id));
      element.focus();
      return element;
    };
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    render(<ListView store={h.store} rootId="nav" />, h.panel);
    const original = h.canvas.getTree();
    const originalDoc = view.state.doc;
    const clipboard: Record<string, string> = {};
    expect(clipboardEvent(focusRow("source"), "copy", clipboard).defaultPrevented).toBe(true);
    expect(parseBlockClipboard(clipboard["text/plain"]!)?.blocks).toMatchObject([source]);
    expect(clipboard["text/html"]).toContain("/guide");
    expect(view.state.doc).toBe(originalDoc);

    const lockedClipboard: Record<string, string> = {};
    expect(clipboardEvent(focusRow("locked"), "cut", lockedClipboard).defaultPrevented).toBe(true);
    expect(parseBlockClipboard(lockedClipboard["text/plain"]!)?.blocks).toMatchObject([locked]);
    expect(view.state.doc).toBe(originalDoc);
    expect(document.activeElement).toBe(button(row("locked")));

    const destination = focusRow("target");
    for (const payload of [
      "普通文本",
      JSON.stringify({
        v: 1,
        blocks: [source, { id: "wrong", type: "core/paragraph", attrs: { text: "普通段落" } }],
      }),
    ]) {
      expect(clipboardEvent(destination, "paste", { "text/plain": payload }).defaultPrevented).toBe(true);
      expect(view.state.doc).toBe(originalDoc);
      expect(document.activeElement).toBe(destination);
    }

    expect(clipboardEvent(destination, "paste", clipboard).defaultPrevented).toBe(true);
    const pasted = h.canvas.getTree();
    const converted = pasted.blocks[0]!.children![1]!;
    expect(converted).toMatchObject({ ...target, type: "core/navigation-submenu" });
    const inserted = converted.children![0]!;
    const childMenu = source.children[0]!;
    const childLink = childMenu.children[0]!;
    expect(inserted).toMatchObject({
      type: source.type,
      attrs: source.attrs,
      children: [{
        type: childMenu.type,
        attrs: childMenu.attrs,
        children: [{ type: childLink.type, attrs: childLink.attrs }],
      }],
    });
    const newIds = [inserted.id, inserted.children![0]!.id, inserted.children![0]!.children![0]!.id];
    expect(new Set(newIds).size).toBe(3);
    expect(newIds.every((id) => id && ![source.id, childMenu.id, childLink.id].includes(id))).toBe(true);
    expect(pasted.blocks[0]!.children![0]).toEqual(original.blocks[0]!.children![0]);
    expect(pasted.blocks[1]).toEqual(original.blocks[1]);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect((view.state.selection as NodeSelection).node.attrs.id).toBe("nav");
    expect(row("target").getAttribute("aria-expanded")).toBe("true");
    expect(document.activeElement).toBe(button(row(inserted.id)));

    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(h.canvas.getTree()).toEqual(original);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(h.canvas.getTree()).toEqual(pasted);

    const cutClipboard: Record<string, string> = {};
    expect(clipboardEvent(focusRow("source"), "cut", cutClipboard).defaultPrevented).toBe(true);
    expect(parseBlockClipboard(cutClipboard["text/plain"]!)?.blocks).toMatchObject([source]);
    expect(h.canvas.getTree().blocks[0]!.children).toEqual(pasted.blocks[0]!.children!.slice(1));
    expect(document.activeElement).toBe(button(row("target")));
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(h.canvas.getTree()).toEqual(pasted);
  });

  it("剪切最后一个导航链接后可以从空列表按快捷键撤销", () => {
    const link = { id: "only", type: "core/navigation-link", attrs: { label: "唯一链接", url: "/only" } };
    const h = mount({ v: 1, blocks: [{ id: "nav", type: "core/navigation", children: [link] }] });
    render(<ListView store={h.store} rootId="nav" />, h.panel);
    const item = button(rows(h)[0]!);
    item.focus();
    clipboardEvent(item, "cut");
    expect(rows(h)).toHaveLength(0);
    expect(document.activeElement).toBe(tree(h));
    const event = new KeyboardEvent("keydown", { key: "z", code: "KeyZ", ctrlKey: true, bubbles: true, cancelable: true });
    tree(h).dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    expect(h.canvas.getTree().blocks[0]!.children).toMatchObject([link]);
    expect(document.activeElement).toBe(button(rows(h)[0]!));
  });

  it("父列表只列子项，菜单与追加保留父选区，遵守锁和撤销，失根不显示整文", () => {
    const h = mount({
      v: 1,
      blocks: [
        { id: "outside", type: "core/paragraph", attrs: { text: "外部" } },
        {
          id: "group",
          type: "core/group",
          children: [
            {
              id: "list",
              type: "core/list",
              children: [
                { id: "one", type: "core/list-item", attrs: { text: "一" } },
                { id: "two", type: "core/list-item", attrs: { text: "二" } },
              ],
            },
          ],
        },
        { id: "tail", type: "core/paragraph", attrs: { text: "文末" } },
      ],
    });
    const view = h.canvas.view;
    const root = () => findById(view.state.doc, "list")!;
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, root().pos)));
    render(null, h.panel);
    view.focus();
    render(
      <ListView store={h.store} rootId="list" onLockBlock={(id) => h.lockRequests.push(id)} />,
      h.panel,
    );
    expect(document.activeElement).toBe(view.dom);
    expect(labels(h)).toEqual(["一", "二"]);
    const original = view.state.doc;
    const option = rows(h)[0]!.querySelector('[aria-label="选项"]')!;
    option.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
    expect((view.state.selection as NodeSelection).node.attrs.id).toBe("list");
    click(menuItems(rows(h)[0]!).get("创建副本")!);
    expect(root().node.childCount).toBe(3);
    expect((view.state.selection as NodeSelection).node.attrs.id).toBe("list");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(original)).toBe(true);
    click(menuItems(rows(h)[0]!).get("在之后添加")!);
    expect(root().node.child(1).type.name).toBe("core_list_item");
    expect(root().node.child(1).textContent).toBe("");
    expect(undo(view.state, view.dispatch)).toBe(true);
    const append = () => h.panel.querySelector<HTMLButtonElement>(".npe-lv__append")!;
    click(append());
    expect(root().node.childCount).toBe(3);
    expect(root().node.lastChild!.textContent).toBe("");
    expect(root().node.lastChild!.attrs.id).toBeTruthy();
    expect((view.state.selection as NodeSelection).node.attrs.id).toBe("list");
    expect(h.canvas.getTree().blocks.map((block) => block.id)).toEqual([
      "outside",
      "group",
      "tail",
    ]);
    expect(view.state.doc.lastChild!.textContent).toBe("文末");
    expect(undo(view.state, view.dispatch)).toBe(true);
    view.dispatch(
      view.state.tr.setNodeMarkup(root().pos, undefined, {
        ...root().node.attrs,
        templateLock: "insert",
      }),
    );
    expect(append().disabled).toBe(true);
    const locked = menuItems(rows(h)[0]!);
    expect(locked.get("创建副本")!.disabled).toBe(true);
    expect(locked.get("在之前添加")!.disabled).toBe(true);
    expect([...locked.keys()].some((label) => label.startsWith("剪切"))).toBe(false);
    toggleMenu(rows(h)[0]!);
    h.canvas.setTree({ v: 1, blocks: SAMPLE.blocks });
    h.store.notify();
    expect(rows(h)).toEqual([]);
    expect(h.panel.querySelector(".npe-lv__append")).toBeNull();
    render(<ListView store={h.store} rootId={SAMPLE.blocks[0]!.id} />, h.panel);
    expect(rows(h)).toEqual([]);
    render(<ListView store={h.store} />, h.panel);
    expect(labels(h)).toEqual(["题目", "段落", "段落", "组"]);
    h.canvas.setTree({ v: 1, blocks: [
      { id: "section", type: "core/group", attrs: { templateLock: "contentOnly" }, children: [
        { id: "navigation", type: "core/navigation", children: [
          { id: "nav-link", type: "core/navigation-link", attrs: { label: "首页", url: "/" } },
        ] },
      ] },
      { id: "outside", type: "core/paragraph", attrs: { text: "外部" } },
    ] });
    render(<ListView store={h.store} rootId="navigation" />, h.panel);
    expect(rows(h).map(row => row.dataset.blockId)).toEqual(["nav-link"]);
    expect(rows(h)[0]!.draggable).toBe(false);
    expect(h.panel.querySelector(".npe-lv__append")).toBeNull();
    h.canvas.setTree({ v: 1, blocks: SAMPLE.blocks });
    h.store.notify();
    expect(rows(h)).toEqual([]);

  });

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
      data: { type: { supports: [] } },
      ui,
      announce: (text: string) => {
        h.said.push(text);
      },
    } as unknown as AppServices;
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
    // 目录扩充后段落不保证在前六项；走真实搜索后选择明确的类型。
    await act(() => {
      const search = document.querySelector<HTMLInputElement>(".npe-quick input")!;
      search.value = "段落";
      search.dispatchEvent(new Event("input", { bubbles: true }));
    });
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
    const original = button(rows(h)[2]!);
    original.focus();
    const documentFocus = vi.spyOn(document, "hasFocus").mockReturnValue(true);
    const context = (index: number) => {
      const event = new MouseEvent("contextmenu", { bubbles: true, cancelable: true, clientX: 125, clientY: 225 });
      button(rows(h)[index]!).dispatchEvent(event); return event;
    };
    expect(context(0).defaultPrevented).toBe(true);
    expect(selectedText(h)).toBe("第二段");
    const popup = document.body.querySelector<HTMLElement>('.npe-c-popover[role="menu"]')!;
    expect(popup.style.left).toBe("125px"); expect(popup.style.top).toBe("225px");
    press(popup, "Escape");
    expect(document.activeElement).toBe(original);
    click(button(rows(h)[0]!));
    click(button(rows(h)[1]!), { shiftKey: true });
    const before = h.canvas.view.state.selection;
    expect(context(0).defaultPrevented).toBe(true);
    expect(h.canvas.view.state.selection.eq(before)).toBe(true);
    press(document.body.querySelector<HTMLElement>('.npe-c-popover[role="menu"]')!, "Escape");
    setCanvasPreferences(h.canvas.view, { ...canvasPreferences(h.canvas.view.state), allowRightClickOverrides: false });
    expect(context(2).defaultPrevented).toBe(false);
    expect(h.canvas.view.state.selection.eq(before)).toBe(true);
    setCanvasPreferences(h.canvas.view, { ...canvasPreferences(h.canvas.view.state), allowRightClickOverrides: true });
    h.canvas.view.setProps({ editable: () => false });
    expect(context(2).defaultPrevented).toBe(false);
    expect(document.body.querySelector('.npe-c-popover[role="menu"]')).toBeNull();
    documentFocus.mockRestore();

  });

  it("Shift 点击和键盘按同级范围扩选、倒选收缩，跨父不改选区，祖孙对齐父层", () => {
    const h = mount({
      ...SAMPLE,
      blocks: [
        ...SAMPLE.blocks.slice(0, 3),
        {
          ...SAMPLE.blocks[3],
          children: [
            ...SAMPLE.blocks[3]!.children!,
            {
              id: "gggggggggggggggggggggg",
              type: "core/group",
              children: [
                { id: "hhhhhhhhhhhhhhhhhhhhhh", type: "core/paragraph", attrs: { text: "孙" } },
              ],
            },
            { id: "iiiiiiiiiiiiiiiiiiiiii", type: "core/separator" },
          ],
        },
        {
          id: "jjjjjjjjjjjjjjjjjjjjjj",
          type: "core/group",
          children: [
            { id: "kkkkkkkkkkkkkkkkkkkkkk", type: "core/paragraph", attrs: { text: "另父" } },
          ],
        },
      ],
    });
    const picked = () =>
      rows(h)
        .filter((row) => row.getAttribute("aria-selected") === "true")
        .map((row) => Number(row.dataset.row));
    const shiftPress = (key: string) =>
      tree(h).dispatchEvent(new KeyboardEvent("keydown", { key, shiftKey: true, bubbles: true }));
    click(button(rows(h)[0]!));
    click(button(rows(h)[2]!), { shiftKey: true });
    expect(picked()).toEqual([0, 1, 2]);
    expect(h.said.at(-1)).toBe("已选中 3 个区块");

    click(rows(h)[3]!.querySelector(".npe-lv__expander")!);
    click(rows(h)[6]!.querySelector(".npe-lv__expander")!);
    click(rows(h)[9]!.querySelector(".npe-lv__expander")!);
    // 行 4、5、6、8 是同父兄弟；行 7 是孙，行 10 属于另一父节点。
    click(button(rows(h)[8]!));
    expect(picked()).toEqual([8]);
    expect(h.canvas.view.state.selection).toBeInstanceOf(NodeSelection);
    expect(blockRange(h.canvas.view.state)).toBeNull();
    click(button(rows(h)[4]!), { shiftKey: true });
    expect(picked()).toEqual([4, 5, 6, 8]);
    expect(h.canvas.view.state.selection).toBeInstanceOf(SiblingSelection);
    expect(blockRange(h.canvas.view.state)?.count).toBe(4);
    expect(h.canvas.view.state.selection.anchor).toBeGreaterThan(
      h.canvas.view.state.selection.head,
    );
    click(button(rows(h)[5]!), { shiftKey: true });
    expect(picked()).toEqual([5, 6, 8]);
    const sameParent = h.canvas.view.state.selection;
    click(button(rows(h)[10]!), { shiftKey: true });
    expect(h.canvas.view.state.selection.eq(sameParent)).toBe(true);
    expect(picked()).toEqual([5, 6, 8]);

    click(button(rows(h)[6]!));
    click(button(rows(h)[7]!), { shiftKey: true });
    expect(picked()).toEqual([6]);
    expect(h.canvas.view.state.selection).toBeInstanceOf(NodeSelection);
    click(button(rows(h)[4]!));
    click(button(rows(h)[7]!), { shiftKey: true });
    expect(picked()).toEqual([4, 5, 6]);

    click(button(rows(h)[5]!));
    shiftPress("ArrowUp");
    expect(picked()).toEqual([4, 5]);
    shiftPress("ArrowDown");
    expect(picked()).toEqual([5]);
    shiftPress("ArrowDown");
    expect(picked()).toEqual([5, 6]);
    shiftPress("Home");
    expect(picked()).toEqual([0, 1, 2, 3]);
    click(button(rows(h)[4]!));
    shiftPress("End");
    expect(picked()).toEqual([4]);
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
    press(tree(h), "ArrowDown");
    const selectionBeforeCollapse = h.canvas.view.state.selection;
    tree(h).dispatchEvent(new KeyboardEvent("keydown", { key: "l", code: "KeyL", altKey: true, bubbles: true, cancelable: true }));
    expect(rows(h)).toHaveLength(6);
    expect(document.activeElement).toBe(button(rows(h)[4]!));
    expect(h.canvas.view.state.selection.eq(selectionBeforeCollapse)).toBe(true);
    press(tree(h), "ArrowLeft");
    press(tree(h), "ArrowLeft");
    expect(rows(h)).toHaveLength(4);
    press(tree(h), "Home");
    press(tree(h), "Enter");
    expect(selectedText(h)).toBe("题目");
    const collapseFromCanvas = new Event("npe:collapse-list-view", { cancelable: true });
    h.canvas.events.dispatchEvent(collapseFromCanvas);
    expect(collapseFromCanvas.defaultPrevented).toBe(true);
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

  it("输入两段后立即从列表菜单上移，撤销与重做保留文字和区块 ID", () => {
    const h = mount({ v: 1, blocks: [{ id: "first", type: "core/paragraph" }] });
    const { view } = h.canvas;
    const clock = vi.spyOn(Date, "now").mockReturnValue(1_000);
    try {
      view.dispatch(view.state.tr.insertText("第一段"));
      expect(splitBlock(view.state, view.dispatch)).toBe(true);
      view.dispatch(view.state.tr.insertText("第二段"));
      const before = h.canvas.getTree();
      expect(before.blocks.map((block) => block.attrs?.text)).toEqual(["第一段", "第二段"]);

      click(menuItems(rows(h)[1]!).get("上移")!);
      const moved = h.canvas.getTree();
      expect(moved.blocks).toEqual([before.blocks[1], before.blocks[0]]);
      expect(selectedText(h)).toBe("第二段");

      press(button(rows(h)[0]!), "z", { code: "KeyZ", ctrlKey: true, cancelable: true });
      expect(h.canvas.getTree()).toEqual(before);
      press(button(rows(h)[1]!), "Z", { code: "KeyZ", ctrlKey: true, shiftKey: true, cancelable: true });
      expect(h.canvas.getTree()).toEqual(moved);
    } finally {
      clock.mockRestore();
    }
  });

  it("行菜单删除与解除组保留目标行、子块选区和历史，并遵守容器限制", () => {
    const h = mount();
    click(rows(h)[1]!.querySelector('[aria-label="选项"]')!);
    const labels = [...document.querySelectorAll('[role="menuitem"] .npe-c-menu__text > span')].map(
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

    expect(undo(h.canvas.view.state, h.canvas.view.dispatch)).toBe(true);
    const before = h.canvas.getTree();
    // 菜单打开时画布仍选着另一行，执行必须作用于概览中的组。
    const groupMenu = menuItems(rows(h)[3]!);
    expect(selectedText(h)).toBe("题目");
    click(groupMenu.get("解除组合")!);
    const after = h.canvas.getTree();
    expect(after.blocks).toEqual([...before.blocks.slice(0, 3), ...before.blocks[3]!.children!]);
    expect(h.canvas.view.state.selection).toBeInstanceOf(SiblingSelection);
    expect(blockRange(h.canvas.view.state)?.count).toBe(2);
    expect(h.said.at(-1)).toBe("已解除组合");
    expect(undo(h.canvas.view.state, h.canvas.view.dispatch)).toBe(true);
    expect(h.canvas.getTree()).toEqual(before);
    expect(redo(h.canvas.view.state, h.canvas.view.dispatch)).toBe(true);
    expect(h.canvas.getTree()).toEqual(after);
    // 多选包含组时不解除其中某一组；非组也不显示入口。
    h.canvas.setTree(before);
    h.store.notify();
    const view = h.canvas.view;
    const group = findById(view.state.doc, SAMPLE.blocks[3]!.id)!;
    view.dispatch(
      view.state.tr.setSelection(SiblingSelection.betweenBlocks(view.state.doc, 0, group.pos)),
    );
    expect(menuItems(rows(h)[3]!).has("解除组合")).toBe(false);
    toggleMenu(rows(h)[3]!);
    expect(menuItems(rows(h)[0]!).has("解除组合")).toBe(false);
    toggleMenu(rows(h)[0]!);
    for (const attrs of [{ lock: { remove: true } }, { templateLock: "all" }]) {
      h.canvas.setTree({ v: 1, blocks: [{ ...SAMPLE.blocks[3]!, attrs }] });
      h.store.notify();
      expect(menuItems(rows(h)[0]!).has("解除组合")).toBe(false);
      toggleMenu(rows(h)[0]!);
    }
    h.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "parent",
          type: "core/quote",
          attrs: { allowedBlocks: ["core/group"] },
          children: [SAMPLE.blocks[3]!],
        },
      ],
    });
    const blocked = findById(view.state.doc, SAMPLE.blocks[3]!.id)!;
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, blocked.pos)));
    expect(menuItems(rows(h)[1]!).has("解除组合")).toBe(false);
  });

  it("单项锁显示原始小锁和说明，按能力隐藏菜单并通过稳定 ID 打开设置", () => {
    const h = mount({
      ...SAMPLE,
      blocks: SAMPLE.blocks.map((block, index) => ({
        ...block,
        attrs: {
          ...block.attrs,
          lock: index === 0 ? { move: true } : index === 1 ? { remove: true } : {},
        },
      })),
    });
    const view = h.canvas.view;
    const original = view.state;
    const moveLocked = rows(h)[0]!;
    const removeLocked = rows(h)[1]!;
    const icon = moveLocked.querySelector(".npe-lv__lock svg")!;
    expect(icon.getAttribute("width")).toBe("24");
    expect(icon.getAttribute("height")).toBe("24");
    expect(icon.getAttribute("aria-hidden")).toBe("true");
    expect(icon.querySelector("path")?.getAttribute("fill-rule")).toBe("evenodd");
    expect(icon.querySelector("path")?.getAttribute("d")).toBe(
      "M15 11h-.2V9c0-1.5-1.2-2.8-2.8-2.8S9.2 7.5 9.2 9v2H9c-.6 0-1 .4-1 1v4c0 .6.4 1 1 1h6c.6 0 1-.4 1-1v-4c0-.6-.4-1-1-1zm-1.8 0h-2.5V9c0-.7.6-1.2 1.2-1.2s1.2.6 1.2 1.2v2z",
    );
    expect(moveLocked.querySelector(".npe-lv__lock")?.tagName).toBe("SPAN");
    expect(moveLocked.querySelector(".npe-lv__title")?.nextElementSibling?.className).toBe(
      "npe-lv__lock",
    );
    const descriptionId = moveLocked.getAttribute("aria-describedby")!;
    expect(document.getElementById(descriptionId)?.textContent).toBe("此区块已锁定。");
    expect(button(moveLocked).getAttribute("aria-describedby")).toBe(descriptionId);
    expect(moveLocked.draggable).toBe(false);
    expect(removeLocked.draggable).toBe(true);
    expect(rows(h)[2]!.querySelector(".npe-lv__lock")).toBeNull();
    expect(rows(h)[2]!.hasAttribute("aria-describedby")).toBe(false);

    const moving = menuItems(moveLocked);
    expect(moving.has("上移")).toBe(false);
    expect(moving.has("下移")).toBe(false);
    expect(moving.has("删除")).toBe(true);
    expect(moving.get("复制")?.disabled).toBe(false);
    expect(moving.get("创建副本")?.disabled).toBe(false);
    click(moving.get("解锁")!);
    expect(h.lockRequests).toEqual([SAMPLE.blocks[0]!.id]);
    expect(view.state.doc).toBe(original.doc);
    expect(view.state.selection.eq(original.selection)).toBe(true);

    const removing = menuItems(removeLocked);
    expect(removing.has("删除")).toBe(false);
    expect(removing.has("剪切")).toBe(false);
    expect(removing.has("组合")).toBe(false);
    expect(removing.has("上移")).toBe(true);
    expect(removing.has("下移")).toBe(true);
    expect(removing.get("复制")?.disabled).toBe(false);
    expect(removing.get("创建副本")?.disabled).toBe(false);
    click(removing.get("创建副本")!);
    expect(view.state.doc.childCount).toBe(original.doc.childCount + 1);
    expect(view.state.doc.child(2).attrs.lock).toEqual({ remove: true });

    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        lock: { move: false, remove: false },
      }),
    );
    expect(rows(h)[0]!.querySelector(".npe-lv__lock")).toBeNull();
    expect(rows(h)[0]!.draggable).toBe(true);
    click(menuItems(rows(h)[0]!).get("锁定")!);
    expect(h.lockRequests).toEqual([SAMPLE.blocks[0]!.id, SAMPLE.blocks[0]!.id]);
  });

  it("模板锁继承、单项 false 覆盖和子块锁隔离都反映到行与菜单", () => {
    const h = mount({
      v: 1,
      blocks: [
        {
          id: "gggggggggggggggggggggg",
          type: "core/group",
          attrs: { templateLock: "all" },
          children: [
            { id: "aaaaaaaaaaaaaaaaaaaaaa", type: "core/paragraph", attrs: { text: "继承" } },
            {
              id: "bbbbbbbbbbbbbbbbbbbbbb",
              type: "core/paragraph",
              attrs: { text: "可移动", lock: { move: false } },
            },
            {
              id: "cccccccccccccccccccccc",
              type: "core/paragraph",
              attrs: { text: "可删除", lock: { remove: false } },
            },
            {
              id: "dddddddddddddddddddddd",
              type: "core/paragraph",
              attrs: { text: "全覆盖", lock: { move: false, remove: false } },
            },
          ],
        },
      ],
    });
    const group = rows(h)[0]!;
    expect(group.querySelector(".npe-lv__lock")).toBeNull();
    expect(group.draggable).toBe(true);
    const parentMenu = menuItems(group);
    expect(parentMenu.has("删除")).toBe(true);
    expect(parentMenu.has("下移")).toBe(true);
    expect(parentMenu.get("创建副本")?.disabled).toBe(false);
    expect(parentMenu.has("锁定")).toBe(true);
    toggleMenu(group);
    if (group.getAttribute("aria-expanded") === "false")
      click(group.querySelector(".npe-lv__expander")!);
    expect(rows(h).map((row) => row.draggable)).toEqual([true, false, true, false, true]);
    expect(rows(h).map((row) => !!row.querySelector(".npe-lv__lock"))).toEqual([
      false,
      true,
      true,
      true,
      false,
    ]);
    const inherited = menuItems(rows(h)[1]!);
    expect(inherited.has("删除")).toBe(false);
    expect(inherited.has("上移")).toBe(false);
    expect(inherited.get("复制")?.disabled).toBe(false);
    expect(inherited.get("创建副本")?.disabled).toBe(true);
    expect(inherited.has("在之前添加")).toBe(false);
    expect(inherited.has("在之后添加")).toBe(false);
    expect(inherited.has("解锁")).toBe(true);
    toggleMenu(rows(h)[1]!);
    const movable = menuItems(rows(h)[2]!);
    expect(movable.has("上移")).toBe(true);
    expect(movable.has("删除")).toBe(false);
    toggleMenu(rows(h)[2]!);
    const removable = menuItems(rows(h)[3]!);
    expect(removable.has("上移")).toBe(false);
    expect(removable.has("删除")).toBe(true);
    toggleMenu(rows(h)[3]!);
    const overridden = menuItems(rows(h)[4]!);
    expect(overridden.has("锁定")).toBe(true);
    expect(overridden.has("删除")).toBe(true);
    expect(overridden.get("创建副本")?.disabled).toBe(true);
    toggleMenu(rows(h)[4]!);

    const view = h.canvas.view;
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        templateLock: "insert",
      }),
    );
    expect(rows(h)[1]!.draggable).toBe(true);
    expect(rows(h)[1]!.querySelector(".npe-lv__lock")).not.toBeNull();
    expect(menuItems(rows(h)[1]!).has("删除")).toBe(false);
    toggleMenu(rows(h)[1]!);
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        templateLock: false,
      }),
    );
    expect(h.panel.querySelector(".npe-lv__lock")).toBeNull();
    expect(menuItems(rows(h)[1]!).get("创建副本")?.disabled).toBe(false);
    toggleMenu(rows(h)[1]!);
    view.dispatch(
      view.state.tr.setNodeMarkup(1, undefined, {
        ...view.state.doc.firstChild!.firstChild!.attrs,
        lock: { move: true, remove: true },
      }),
    );
    expect(rows(h)[1]!.draggable).toBe(false);
    expect(rows(h)[0]!.draggable).toBe(true);
    expect(rows(h)[0]!.querySelector(".npe-lv__lock")).toBeNull();
    const unlockedParent = menuItems(rows(h)[0]!);
    expect(unlockedParent.has("删除")).toBe(true);
    expect(unlockedParent.has("下移")).toBe(true);
    expect(unlockedParent.has("锁定")).toBe(true);
    toggleMenu(rows(h)[0]!);
    h.canvas.setTree({ v: 1, blocks: [
      { id: "section", type: "core/group", attrs: { templateLock: "contentOnly" }, children: [
        { id: "hidden-container", type: "core/group", attrs: { templateLock: false }, children: [
          { id: "content", type: "core/paragraph", attrs: { text: "可改正文" } },
        ] },
      ] },
      { id: "outside", type: "core/paragraph", attrs: { text: "区段外" } },
    ] });
    h.store.notify();
    const sectionRow = rows(h)[0]!;
    if (sectionRow.getAttribute("aria-expanded") === "false") click(sectionRow.querySelector(".npe-lv__expander")!);
    expect(rows(h).map(row => row.dataset.blockId)).toEqual(["section", "content", "outside"]);
    expect(rows(h)[1]!.getAttribute("aria-level")).toBe("2");
    expect(rows(h)[1]!.draggable).toBe(false);
    const beforeDesign = h.canvas.getTree();
    expect(enterDesignEditing("section")(view.state, view.dispatch, view)).toBe(true);
    h.store.notify();
    const outside = rows(h).find(row => row.dataset.blockId === "outside")!;
    expect(outside.draggable).toBe(false);
    expect(outside.querySelector('[aria-label="选项"]')).toBeNull();
    expect(h.canvas.getTree()).toEqual(beforeDesign);
    expect(exitDesignEditing(view.state, view.dispatch, view)).toBe(true);
    h.store.notify();
    expect(rows(h).find(row => row.dataset.blockId === "outside")!.draggable).toBe(true);

  });

  it("移动锁阻止原生和键盘拿起，多选不提供锁定操作且按整段限制拖动", () => {
    const h = mount({
      ...SAMPLE,
      blocks: SAMPLE.blocks.map((block, index) => ({
        ...block,
        attrs: { ...block.attrs, lock: { move: index === 0 } },
      })),
    });
    const drag = (row: HTMLElement): Event => {
      const event = new Event("dragstart", { bubbles: true, cancelable: true });
      row.dispatchEvent(event);
      row.dispatchEvent(new Event("dragend", { bubbles: true }));
      return event;
    };
    const original = h.canvas.view.state.doc;
    expect(drag(rows(h)[0]!).defaultPrevented).toBe(true);
    press(tree(h), " ");
    expect(h.said).not.toContain("拿起 标题");
    press(tree(h), "ArrowDown");
    expect(h.canvas.view.state.doc).toBe(original);
    expect(document.activeElement).toBe(button(rows(h)[1]!));

    click(button(rows(h)[0]!));
    click(button(rows(h)[1]!), { shiftKey: true });
    expect(rows(h)[1]!.draggable).toBe(false);
    expect(drag(rows(h)[1]!).defaultPrevented).toBe(true);
    const multiple = menuItems(rows(h)[1]!);
    expect(multiple.has("锁定")).toBe(false);
    expect(multiple.has("解锁")).toBe(false);
    toggleMenu(rows(h)[1]!);
    click(button(rows(h)[1]!));
    expect(rows(h)[1]!.draggable).toBe(true);
    expect(drag(rows(h)[1]!).defaultPrevented).toBe(false);
    press(tree(h), " ");
    expect(h.said.at(-1)).toBe("拿起 段落");
    press(tree(h), " ");
    expect(h.said.at(-1)).toBe("已放下");
  });

  it("未知区块、显式不支持锁和未接回调时均不提供锁定菜单", () => {
    const h = mount(
      {
        v: 1,
        blocks: [
          { id: "aaaaaaaaaaaaaaaaaaaaaa", type: "acme/unknown", attrs: { lock: { move: true } } },
          {
            id: "bbbbbbbbbbbbbbbbbbbbbb",
            type: "core/paragraph",
            attrs: { text: "不支持", lock: { remove: true } },
          },
          { id: "cccccccccccccccccccccc", type: "core/heading", attrs: { text: "可锁定" } },
        ],
      },
      false,
      undefined,
      CORE_BLOCKS.map((definition) =>
        definition.name === "core/paragraph"
          ? { ...definition, supports: { ...definition.supports, lock: false } }
          : definition,
      ),
    );
    for (const row of rows(h).slice(0, 2)) {
      expect(row.querySelector(".npe-lv__lock")).not.toBeNull();
      const items = menuItems(row);
      expect(items.has("锁定")).toBe(false);
      expect(items.has("解锁")).toBe(false);
      toggleMenu(row);
    }
    click(menuItems(rows(h)[2]!).get("锁定")!);
    expect(h.lockRequests).toEqual(["cccccccccccccccccccccc"]);
    render(<ListView store={h.store} />, h.panel);
    expect(menuItems(rows(h)[2]!).has("锁定")).toBe(false);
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

it("动态页面概览展开层级且不写正文，独立锁定，导航点击和原生拖动先确认，取消回焦与转换撤销", async () => {
  const pages = [
    { id: 1, parentId: null, title: "Root", url: "/root" },
    { id: 2, parentId: 1, title: "First child", url: "/first" },
    { id: 3, parentId: 2, title: "Grandchild", url: "/grand" },
    { id: 4, parentId: 1, title: "Second child", url: "/second" },
  ];
  const request = vi
    .spyOn(globalThis, "fetch")
    .mockResolvedValue(
      new Response(
        JSON.stringify({ items: pages, page: 1, pageSize: 100, total: 4, totalPages: 1 }),
      ),
    );
  const h = mount({
    v: 1,
    blocks: [
      { id: "standalone", type: "core/page-list", attrs: { parentPageID: 1 } },
      {
        id: "nav",
        type: "core/navigation",
        children: [
          { id: "list", type: "core/page-list", attrs: { parentPageID: 1 } },
          { id: "neighbor", type: "core/navigation-link", attrs: { label: "Neighbor" } },
        ],
      },
    ],
  });
  const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
  const root = (id: string) => h.panel.querySelector<HTMLElement>(`[data-block-id="${id}"]`)!;
  const page = (owner: string, id: number) =>
    h.panel.querySelector<HTMLElement>(`[data-page-list-id="${owner}"][data-page-id="${id}"]`)!;
  const modal = () => document.body.querySelector<HTMLElement>(".npe-page-list-modal")!;
  const modalButton = (index: number) =>
    modal().querySelectorAll<HTMLButtonElement>(".npe-page-list-modal__buttons button")[index]!;
  try {
    await flush();
    await flush();
    const before = h.canvas.getTree();
    click(root("standalone").querySelector(".npe-lv__expander")!);
    expect(page("standalone", 2).getAttribute("aria-level")).toBe("2");
    expect(page("standalone", 2).draggable).toBe(false);
    expect(page("standalone", 2).querySelector(".npe-lv__lock")).not.toBeNull();
    expect(page("standalone", 2).querySelector(".npe-lv__menu-cell button")).toBeNull();
    click(page("standalone", 2).querySelector(".npe-lv__expander")!);
    expect(page("standalone", 3).getAttribute("aria-level")).toBe("3");
    click(button(page("standalone", 2)));
    expect(modal()).toBeNull();
    expect(h.canvas.getTree()).toEqual(before);
    click(root("nav").querySelector(".npe-lv__expander")!);
    click(root("list").querySelector(".npe-lv__expander")!);
    expect(page("list", 2).draggable).toBe(true);
    click(button(page("list", 2)));
    expect(modal()).not.toBeNull();
    modalButton(0).click();
    await flush();
    expect(h.canvas.getTree()).toEqual(before);
    expect(document.activeElement).toBe(button(page("list", 2)));
    const drag = new Event("dragstart", { bubbles: true, cancelable: true });
    page("list", 2).dispatchEvent(drag);
    expect(drag.defaultPrevented).toBe(true);
    expect(modal()).not.toBeNull();
    modalButton(0).click();
    await flush();
    press(tree(h), "Enter");
    expect(modal()).not.toBeNull();
    modalButton(1).click();
    await flush();
    expect(h.canvas.getTree().blocks[1]!.children!.map((item) => item.type)).toEqual([
      "core/navigation-submenu",
      "core/navigation-link",
      "core/navigation-link",
    ]);
    expect(h.canvas.view.state.selection.from).toBe(findById(h.canvas.view.state.doc, "nav")!.pos);
    expect(undo(h.canvas.view.state, h.canvas.view.dispatch)).toBe(true);
    await flush();
    expect(h.canvas.getTree()).toEqual(before);
    h.canvas.view.setProps({ editable: () => false });
    h.store.notify();
    click(root("list").querySelector(".npe-lv__expander")!); // 展开状态按真实块身份保留，若已展开则再次打开。
    if (!page("list", 2)) click(root("list").querySelector(".npe-lv__expander")!);
    expect(page("list", 2).draggable).toBe(false);
    click(button(page("list", 2)));
    expect(modal()).toBeNull();
  } finally {
    request.mockRestore();
  }
});
