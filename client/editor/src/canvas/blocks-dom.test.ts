/**
 * 画布 DOM 快照：核心区块各一份，锁住 toDOM 的类名与结构（与前台同一套 np-* 类名，主题样式表才认得）。
 * 改了 toDOM 要同步前台 / 主题样式再更新快照（`npx vitest run -u`）。
 */
import { DOMSerializer } from "prosemirror-model";
import { type Block, type PreviewResult } from "@netpress/editor-sdk";
import { act } from "preact/test-utils";
import { NodeSelection } from "prosemirror-state";
import { describe, expect, it, vi } from "vitest";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { createCanvas } from "./create";
import type { SiteIdentityStore } from "../site-identity";
import { closeHistory, redo, undo } from "prosemirror-history";
import { FieldEdit, isFieldEditOnly } from "../bindings/field-edits";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const serializer = DOMSerializer.fromSchema(schema);

it("未知块只读预览、重试、原地转换及撤销保留同一块的原始数据", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const original: Block = {
    id: "unknown",
    type: "sample/missing",
    name: "保留名称",
    visibility: { viewport: { mobile: false } },
    attrs: { _netpressWpMarkup: ["<section>", "</section>"] },
    children: [{ id: "child", type: "core/paragraph", attrs: { text: "已保存的子内容" } }],
  };
  const result: PreviewResult = { html: '<p><a href="/post">清洗后的内容</a></p>', cacheTags: [] };
  const preview = vi.fn<(block: Block) => Promise<PreviewResult>>()
    .mockResolvedValueOnce(result).mockRejectedValueOnce(new Error("预览失败")).mockResolvedValue(result);
  const listeners = new Set<() => void>();
  const changes = vi.fn();
  const allowedBlocks = [original.type, "core/html"];
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    onChange: changes,
    tree: { v: 1, blocks: [{ id: "parent", type: "core/quote", attrs: { allowedBlocks },
      children: [original, { id: "empty", type: original.type }] }] },
    plugins: {
      preview: { render: preview, subscribe(listener) { listeners.add(listener); return () => listeners.delete(listener); } },
      modules: createModuleRegistry(),
      host: { apiBase: "/api", csrf: { header: "X", token: "t" }, locale: "zh-CN",
        user: { id: 1, name: "编辑", capabilities: [] }, contentId: 1, contentType: "post" },
    },
  });
  const { view } = canvas;
  const unknown = () => mount.querySelector<HTMLElement>('.npe-unknown[data-block-id="unknown"]');
  const keep = () => unknown()?.querySelector<HTMLButtonElement>(".npe-unknown__keep");
  const patchParent = (key: string, value: unknown) =>
    view.dispatch(view.state.tr.setNodeAttribute(0, key, value).setMeta("addToHistory", false));
  try {
    await vi.waitFor(() => expect(unknown()?.querySelector("[inert] a")?.textContent).toBe("清洗后的内容"));
    expect(unknown()?.querySelector(".npe-unknown__warning")?.textContent).toContain(original.type);
    expect(preview).toHaveBeenCalledExactlyOnceWith(original, expect.any(AbortSignal), true);
    expect(mount.querySelector('[data-block-id="empty"] button')).toBeNull();
    expect(changes).not.toHaveBeenCalled();
    const staleButton = keep()!;
    view.setProps({ editable: () => false });
    expect(keep()).toBeNull();
    staleButton.click();
    view.setProps({ editable: () => true });
    expect(keep()).toBe(staleButton);
    patchParent("templateLock", "insert");
    expect(keep()).toBeNull();
    patchParent("templateLock", false);
    patchParent("allowedBlocks", [original.type]);
    expect(keep()).toBeNull();
    patchParent("allowedBlocks", allowedBlocks);
    expect(keep()).toBe(staleButton);
    expect(preview).toHaveBeenCalledTimes(1);

    changes.mockClear();
    const saved = canvas.getTree();
    for (const listener of listeners) listener();
    expect(keep()).toBeNull();
    staleButton.click();
    await act(() => new Promise((resolve) => setTimeout(resolve, 340)));
    const retry = unknown()?.querySelector<HTMLButtonElement>(".npe-preview--error button");
    expect(retry).toBeTruthy();
    expect(keep()).toBeNull();
    await act(() => retry!.click());
    await act(() => new Promise((resolve) => setTimeout(resolve, 340)));
    expect(preview).toHaveBeenCalledTimes(3);
    expect(changes).not.toHaveBeenCalled();
    keep()!.click();
    expect(changes).toHaveBeenCalledTimes(1);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(view.hasFocus()).toBe(true);
    expect(canvas.getTree().blocks[0]!.children![0]).toEqual({
      id: original.id, type: "core/html", name: original.name, visibility: original.visibility, attrs: { html: result.html },
    });
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(saved);
  } finally { canvas.destroy(); mount.remove(); }
  expect(listeners.size).toBe(0);
});

it("站点文案共享、文字撤销、中文合成及只读都不把文案写入原子区块", async () => {
  const listeners = new Set<() => void>();
  let snapshot = { name: "站点", description: "", url: "https://example.test/", editable: true, loaded: true };
  const service = {
    get: () => snapshot,
    subscribe: (listener: () => void) => { listeners.add(listener); return () => listeners.delete(listener); },
    load: async () => {},
    edit: (field: "name" | "description", value: string) => {
      snapshot = { ...snapshot, [field]: value };
      for (const listener of listeners) listener();
    },
  } as unknown as SiteIdentityStore;
  const host = document.createElement("div");
  document.body.append(host);
  const changes: unknown[] = [];
  const siteOnly: boolean[] = [];
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, siteIdentity: service,
    onChange: (tree) => changes.push(tree),
    onTransaction: (transaction) => { if (transaction.docChanged) siteOnly.push(isFieldEditOnly(transaction)); },
    tree: { v: 1, blocks: [
      { id: "one", type: "core/site-title" },
      { id: "two", type: "core/site-title" },
      { id: "tagline", type: "core/site-tagline" },
    ] },
  });
  const tick = () => new Promise((resolve) => setTimeout(resolve, 30));
  try {
    const editors = host.querySelectorAll<HTMLElement>(".npe-site-identity .ProseMirror");
    const first = editors[0]!;
    first.style.whiteSpace = "pre-wrap";
    expect(host.querySelector("h1 a")?.getAttribute("href")).toBe(snapshot.url);
    expect(editors[2]!.dataset.empty).toBe("true");
    const tree = canvas.getTree();
    first.focus();
    first.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
    first.textContent = "中文站点";
    first.dispatchEvent(new InputEvent("input", { bubbles: true, isComposing: true }));
    await tick();
    expect(snapshot.name).toBe("站点");
    first.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
    await tick();
    expect(snapshot.name).toBe("中文站点");
    expect(editors[1]!.textContent).toBe("中文站点");
    expect(canvas.getTree()).toEqual(tree);
    await new Promise((resolve) => setTimeout(resolve, 550));
    first.dispatchEvent(new KeyboardEvent("keydown", { key: "z", ctrlKey: true, bubbles: true }));
    await tick();
    expect(snapshot.name).toBe("站点");
    expect(editors[1]!.textContent).toBe("站点");
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(snapshot.name).toBe("中文站点");
    expect(canvas.getTree()).toEqual(tree);
    expect(changes).toHaveLength(0);
    expect(siteOnly).toEqual([true, true, true]);
    canvas.view.dispatch(closeHistory(canvas.view.state.tr.setNodeMarkup(0, undefined, {
      ...canvas.view.state.doc.firstChild!.attrs, level: 3,
    })));
    expect(changes).toHaveLength(1);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(snapshot.name).toBe("中文站点");
    expect(canvas.getTree()).toEqual(tree);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(snapshot.name).toBe("站点");
    expect(editors[1]!.textContent).toBe("站点");
    const step = new FieldEdit("name", "站点", "中文站点", "site");
    expect(FieldEdit.fromJSON(schema, step.toJSON()).invert().target).toBe("site");
    expect(FieldEdit.fromJSON(schema, new FieldEdit("old", "before", "after").toJSON()).target).toBe("field");
    snapshot = { ...snapshot, editable: false, name: "只读站点" };
    for (const listener of listeners) listener();
    expect(first.getAttribute("contenteditable")).toBe("false");
    expect(first.textContent).toBe("只读站点");
    expect(JSON.stringify(canvas.getTree())).not.toContain("只读站点");
  } finally { canvas.destroy(); host.remove(); }
  expect(listeners.size).toBe(0);
});

function html(block: object): string {
  const doc = treeToDoc(codec, { v: 1, blocks: [block as never] });
  const container = document.createElement("div");
  container.appendChild(serializer.serializeFragment(doc.content));
  return container.innerHTML;
}

const SAMPLES: Record<string, object> = {
  "core/site-logo": { id: "logo", type: "core/site-logo", attrs: { width: 120 } },
  "core/site-title": { id: "site-title", type: "core/site-title", attrs: { level: 2, textAlign: "center", isLink: false } },
  "core/spacer": { id: "spacer", type: "core/spacer", attrs: { height: "10rem", anchor: "break" } },
  "core/site-tagline": { id: "site-tagline", type: "core/site-tagline", attrs: { level: 0 } },
  "core/footnotes": {
    id: "notes",
    type: "core/footnotes",
    attrs: {
      notes: [{ id: "11111111-1111-4111-8111-111111111111", content: "脚注<strong>正文</strong>" }],
    },
  },
  "core/paragraph": {
    id: "a",
    type: "core/paragraph",
    attrs: { text: "段 <em>落</em>", align: "center", dropCap: true },
  },
  "core/heading": {
    id: "a",
    type: "core/heading",
    attrs: { text: "标题", level: 3, anchor: "top" },
  },
  "core/list": {
    id: "a",
    type: "core/list",
    attrs: { ordered: true, start: 3 },
    children: [
      { id: "b", type: "core/list-item", attrs: { text: "一" } },
      {
        id: "c",
        type: "core/list-item",
        attrs: { text: "二" },
        children: [
          {
            id: "d",
            type: "core/list",
            children: [{ id: "e", type: "core/list-item", attrs: { text: "二一" } }],
          },
        ],
      },
    ],
  },
  "core/quote": {
    id: "a",
    type: "core/quote",
    attrs: { text: "引", citation: "出处", align: "wide" },
    children: [{ id: "b", type: "core/paragraph", attrs: { text: "第二段" } }],
  },
  "core/code": {
    id: "a",
    type: "core/code",
    attrs: { text: "let x = 1;\nx++;", language: "javascript" },
  },
  "core/markdown": {
    id: "a",
    type: "core/markdown",
    attrs: { source: "# 标题\n\n&amp; <tag>\n  源码" },
  },
  "core/image": {
    id: "a",
    type: "core/image",
    attrs: {
      media: 7,
      src: "/a.png",
      alt: "山",
      caption: "说明",
      width: 800,
      height: 600,
      align: "center",
      link: "https://x",
      className: "hero",
    },
  },
  "core/gallery": {
    id: "a",
    type: "core/gallery",
    attrs: { items: [1, 2, 3], columns: 3, caption: "三张" },
  },
  "core/video": {
    id: "a",
    type: "core/video",
    attrs: { media: 9, src: "/v.mp4", poster: "/p.jpg", controls: true },
  },
  "core/embed": {
    id: "a",
    type: "core/embed",
    attrs: { url: "https://www.bilibili.com/video/BV1xx411c7mD", provider: "bilibili" },
  },
  "core/separator": { id: "a", type: "core/separator", attrs: { style: "wide" } },
  "core/buttons": {
    id: "a",
    type: "core/buttons",
    children: [
      {
        id: "b",
        type: "core/button",
        attrs: { text: "去看看", url: "https://x", target: "_blank", style: "outline" },
      },
      { id: "c", type: "core/button", attrs: { text: "了解更多", url: "https://y" } },
    ],
  },
  "core/cover": {
    id: "a",
    type: "core/cover",
    attrs: { src: "/cover.png", alt: "封面", dimRatio: 50, contentPosition: "bottom right" },
    children: [{ id: "b", type: "core/paragraph", attrs: { text: "盖字" } }],
  },
  "core/columns": {
    id: "a",
    type: "core/columns",
    attrs: { verticalAlign: "bottom", align: "wide" },
    children: [
      {
        id: "b",
        type: "core/column",
        attrs: { width: "33.33%" },
        children: [{ id: "d", type: "core/paragraph", attrs: { text: "左" } }],
      },
      {
        id: "c",
        type: "core/column",
        attrs: { width: "66.67%" },
        children: [{ id: "e", type: "core/paragraph", attrs: { text: "右" } }],
      },
    ],
  },
  "core/group": {
    id: "a",
    type: "core/group",
    attrs: {
      tagName: "section",
      backgroundColor: "primary",
      textColor: "base",
      padding: "40",
      anchor: "hero",
      align: "full",
    },
    children: [{ id: "b", type: "core/paragraph", attrs: { text: "组" } }],
  },
  "core/table": {
    id: "a",
    type: "core/table",
    attrs: {
      rows: [{ cells: ["名", "值"] }, { cells: ["甲", "<strong>1</strong>"] }],
      hasHeader: true,
      caption: "表",
    },
  },
  "core/navigation": {
    id: "navigation",
    type: "core/navigation",
    children: [
      { id: "nav-link", type: "core/navigation-link", attrs: { label: "栏目", url: "/column" } },
    ],
  },
  "core/page-list": { id: "pages", type: "core/page-list" },
  "core/navigation-overlay-close": {
    id: "nav-close",
    type: "core/navigation-overlay-close",
    attrs: { displayMode: "both", text: "<strong>关闭</strong>" },
  },
  "core/navigation-link": {
    id: "nav-link",
    type: "core/navigation-link",
    attrs: { label: "链接", url: "/link" },
  },
  "core/navigation-submenu": {
    id: "nav-submenu",
    type: "core/navigation-submenu",
    attrs: { label: "子菜单" },
    children: [{ id: "nav-child", type: "core/navigation-link", attrs: { label: "子链接" } }],
  },
  "core/freeform": { id: "f", type: "core/freeform", attrs: { html: "<p>经典</p>" } },
  "core/html": { id: "a", type: "core/html", attrs: { html: "<b>raw</b>" } },
};

describe("核心区块的画布 DOM", () => {
  for (const [name, block] of Object.entries(SAMPLES)) {
    it(name, () => {
      expect(html(block)).toMatchSnapshot();
    });
  }

  it("核心区块都在镜像里", () => {
    const names = CORE_BLOCKS.map((definition) => definition.name);
    expect(new Set(names).size).toBe(names.length);
    for (const definition of CORE_BLOCKS) {
      const node = schema.nodes[nodeName(definition.name)];
      expect(node, definition.name).toBeDefined();
      expect(node!.spec.npeBlock, definition.name).toBe(true);
      expect(node!.spec.toDOM, definition.name).toBeTypeOf("function");
    }
    for (const [name, sample] of Object.entries(SAMPLES)) {
      expect(names, name).toContain(name);
      expect(sample, name).toHaveProperty("type", name);
      expect(treeToDoc(codec, { v: 1, blocks: [sample as never] }).firstChild!.type.name).toBe(nodeName(name));
    }
  });
});
