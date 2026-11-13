import { __, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { h, render as renderUi } from "preact";
import { act } from "preact/test-utils";
import { history, undo } from "prosemirror-history";
import { EditorState, NodeSelection } from "prosemirror-state";
import { describe, expect, it, vi } from "vitest";
import { createModuleRegistry } from "../../plugins/modules";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createCanvas } from "../create";
import { queryContext } from "../query";
import { createQueryCompatibilityPlugin, queryCompatibilityKey, querySupportsClientNavigation } from "../query-navigation";
import { treeToDoc } from "../../serialize/json";
import { PostTemplatePanel } from "../../inspector/PostTemplatePanel";
import { PostTemplateControls } from "../../toolbar/PostTemplateControls";
import { createStore } from "../../ui/store";

const definitions: BlockDefinition[] = [
  ...CORE_BLOCKS,
  {
    name: "core/query",
    title: "循环查询",
    category: "theme",
    icon: "list",
    attributes: {
      search: { type: "string", default: "" },
      order: { type: "string", default: "asc" },
      enhancedPagination: { type: "boolean", default: false },
    },
    content: { kind: "blocks" },
  },
  {
    name: "core/post-template",
    title: "文章模板",
    category: "theme",
    icon: "posts",
    attributes: { layout: { type: "object" } },
    supports: { layout: true, interactivity: true },
    content: { kind: "blocks" },
    parent: ["core/query"],
  },
  {
    name: "core/post-title",
    title: "标题",
    category: "theme",
    icon: "heading",
    attributes: { level: { type: "integer", default: 2 } },
    supports: { interactivity: { clientNavigation: true } },
    content: { kind: "none" },
  },
];

describe("循环查询画布", () => {
  it("真实查询上下文、点击结果编辑同一模板、改条件与撤销、空结果和过期响应均不污染正文", async () => {
    const host = document.createElement("div");
    document.body.append(host);
    const requests: Block[] = [];
    const delayed: Array<(value: PreviewResult) => void> = [];
    const markup = (block: Block, parentName = ""): string => {
      if (block.type === "core/post-title") {
        const tag = `h${String(block.attrs?.level ?? 2)}`;
        return `<${tag} class="np-post-title">${parentName}</${tag}>`;
      }
      const names =
        block.attrs?.search === "none"
          ? []
          : block.attrs?.search === "alpha"
            ? ["Alpha"]
          : parentName
            ? [`${parentName} child`]
            : block.attrs?.order === "desc"
              ? ["Beta", "Alpha"]
              : ["Alpha", "Beta"];
      return `<div class="np-query"><ul class="np-post-template">${names.map((name) => `<li class="np-post-template__item post-${name.startsWith("Alpha") ? 1 : 2}">${(block.children?.[0]?.children ?? []).map((child) => markup(child, name)).join("")}</li>`).join("")}</ul></div>`;
    };
    const render = (block: Block): Promise<PreviewResult> => {
      requests.push(block);
      if (block.attrs?.search === "slow") return new Promise((resolve) => delayed.push(resolve));
      return Promise.resolve({
        html: markup(block),
        styles:
          block.attrs?.search === "none"
            ? []
            : [`ul{order:${block.attrs?.order === "desc" ? 2 : 1}}`],
        cacheTags: [],
      });
    };
    const canvas = createCanvas(host, {
      definitions,
      tree: {
        v: 1,
        blocks: [
          {
            id: "query",
            type: "core/query",
            children: [
              {
                id: "template",
                type: "core/post-template",
                children: [{ id: "title", type: "core/post-title" }],
              },
            ],
          },
        ],
      },
      plugins: {
        preview: { render },
        modules: createModuleRegistry(),
        host: {
          apiBase: "/api/v1",
          csrf: { header: "X", token: "t" },
          locale: "zh-CN",
          user: { id: 1, name: "a", capabilities: [] },
          contentId: 7,
          contentType: "post",
        },
      },
    });
    const view = canvas.view;
    const activeTitle = () => host.querySelector(".npe-query-template__active h2")?.textContent;
    const change = (patch: Record<string, unknown>) =>
      view.dispatch(
        view.state.tr.setNodeMarkup(0, undefined, { ...view.state.doc.child(0).attrs, ...patch }),
      );
    try {
      view.state.doc.check();
      expect(view.state.schema.nodes.doc!.validContent(view.state.doc.child(0).content)).toBe(
        false,
      );
      await vi.waitFor(() => expect(activeTitle()).toBe("Alpha"));
      expect(host.querySelectorAll(".npe-query-template__list > li")).toHaveLength(2);
      // 模板显示控件保留作者类、未知布局字段和全部子区块。
      const controls = document.body.appendChild(document.createElement("div"));
      const store = createStore(canvas, null);
      const templateDefinition = canvas.codec.definitions.get("core/post-template")!;
      const template = () => view.state.doc.firstChild!.firstChild!;
      const showControls = () => act(() => renderUi(h("div", null,
        h(PostTemplateControls, { store, node: template(), definition: templateDefinition, announce: () => {} }),
        h(PostTemplatePanel, { store, node: template(), definition: templateDefinition, prefix: "template", announce: () => {} }),
      ), controls));
      view.dispatch(view.state.tr.setNodeMarkup(1, undefined, { ...template().attrs, className: "is-grid author-class", layout: { type: "grid", columnCount: 4, future: "kept" } }));
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 1)));
      showControls();
      const displayButton = (key: string) => controls.querySelector<HTMLButtonElement>(`[aria-label="${__(key)}"]`)!;
      act(() => displayButton("PostTemplate.ListView").click());
      expect(template().attrs.layout).toMatchObject({ type: "default", future: "kept", columnCount: 4 });
      expect(host.querySelector<HTMLElement>(".npe-query-template__list")?.dataset.layout).toBe("default");
      expect(template().attrs.className).toBe("is-grid author-class");
      showControls();
      act(() => displayButton("PostTemplate.GridView").click());
      showControls();
      const columns = controls.querySelector<HTMLInputElement>("#template-columns")!;
      expect(columns.hasAttribute("max")).toBe(false);
      expect(controls.querySelector<HTMLInputElement>('input[type="range"]')?.max).toBe("16");
      act(() => { columns.value = "5"; columns.dispatchEvent(new Event("input", { bubbles: true })); });
      expect(template().attrs.layout).toMatchObject({ type: "grid", columnCount: 5, future: "kept" });
      expect(template().childCount).toBe(1);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(template().attrs.layout.columnCount).toBe(4);
      act(() => renderUi(null, controls));
      controls.remove();
      expect(requests.every((request) => request.type === "core/query")).toBe(true);
      const styles = () => host.querySelector(".npe-query-template > style");
      expect(styles()?.textContent).toBe("ul{order:1}");
      expect(host.querySelector(".npe-query-template__active")?.contains(styles()!)).toBe(false);
      const original = canvas.getTree();
      host.querySelector<HTMLElement>(".npe-query-template__preview")!.click();
      await vi.waitFor(() => expect(activeTitle()).toBe("Beta"));
      expect(queryContext(view.state, 2)?.index).toBe(1);
      expect(canvas.getTree()).toEqual(original);
      expect(styles()?.textContent).toBe("ul{order:1}");
      expect(
        Array.from(host.querySelectorAll(".npe-query-template__list > li")).map(
          (item) => item.querySelector("h2")?.textContent,
        ),
      ).toEqual(["Alpha", "Beta"]);

      change({ order: "desc" });
      await vi.waitFor(() =>
        expect(host.querySelector(".npe-query-template__preview")?.textContent).toBe("Alpha"),
      );
      await vi.waitFor(() => expect(activeTitle()).toBe("Beta"));
      expect(queryContext(view.state, 2)?.selectedId).toBe("post-2");
      await vi.waitFor(() => expect(styles()?.textContent).toBe("ul{order:2}"));
      expect(undo(view.state, view.dispatch)).toBe(true);
      await vi.waitFor(() => expect(activeTitle()).toBe("Beta"));

      change({ search: "alpha" });
      await vi.waitFor(() => expect(host.querySelector(".npe-query-template__preview")?.textContent).toBe("Alpha"));
      expect(host.querySelector(".npe-query-template__active")?.hasAttribute("hidden")).toBe(true);
      change({ search: "" });
      await vi.waitFor(() => {
        expect(host.querySelector(".npe-query-template__active")?.hasAttribute("hidden")).toBe(false);
        expect(activeTitle()).toBe("Beta");
      });

      change({ search: "slow" });
      expect(host.querySelector(".npe-query-template__preview")).toBeNull();
      expect(host.querySelector(".npe-query-template__active")?.hasAttribute("hidden")).toBe(true);
      await vi.waitFor(() => expect(delayed.length).toBeGreaterThan(0));
      expect(styles()?.textContent).toBe("ul{order:1}");
      change({ search: "none" });
      await vi.waitFor(() =>
        expect(host.querySelector(".npe-query-template__notice")?.textContent).toBe("未找到结果。"),
      );
      for (const resolve of delayed)
        resolve({
          html: '<ul class="np-post-template"><li>过期结果</li></ul>',
          cacheTags: [],
          styles: [".stale{display:none}"],
        });
      await Promise.resolve();
      expect(host.textContent).not.toContain("过期结果");
      expect(styles()).toBeNull();
      expect(JSON.stringify(canvas.getTree())).not.toContain("ul{order");
      expect(host.querySelectorAll(".npe-query-template__preview")).toHaveLength(0);
      expect(canvas.getTree().blocks[0]?.children?.[0]?.children).toHaveLength(1);
      expect(canvas.getTree().blocks[0]?.children?.[0]?.children?.[0]?.type).toBe(
        "core/post-title",
      );

      // 内层循环也必须继承外层选中的那篇文章，而不是编辑页的 contentId。
      const inner: Block = {
        id: "inner",
        type: "core/query",
        children: [
          {
            id: "inner-template",
            type: "core/post-template",
            children: [{ id: "inner-title", type: "core/post-title" }],
          },
        ],
      };
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "outer",
            type: "core/query",
            children: [{ id: "outer-template", type: "core/post-template", children: [inner] }],
          },
        ],
      });
      const nestedTitle = () =>
        host.querySelector(".npe-query-template__active .npe-query-template__active h2")
          ?.textContent;
      await vi.waitFor(() => expect(nestedTitle()).toBe("Alpha child"));
      const outerList = host.querySelector(".npe-query-template__list")!;
      await vi.waitFor(() =>
        expect(outerList.querySelector(":scope > .npe-query-template__preview")).not.toBeNull(),
      );
      outerList.querySelector<HTMLElement>(":scope > .npe-query-template__preview")!.click();
      await vi.waitFor(() => expect(nestedTitle()).toBe("Beta child"));
      expect(queryContext(view.state, 4)?.parent?.index).toBe(1);
      const mountedStyles = Array.from(host.querySelectorAll("style[data-np-preview-styles]"));
      expect(mountedStyles.length).toBeGreaterThan(0);
      // 同一历史事件插入不兼容区块后回退，未知区块、绑定与只读各保留其契约。
      const navigationDoc = (children: readonly Block[], bindings?: Block["bindings"]) => treeToDoc(canvas.codec, { v: 1, blocks: [{
        id: "navigation-query", type: "core/query", attrs: { enhancedPagination: true },
        ...(bindings ? { bindings } : {}), children: [{ id: "navigation-template", type: "core/post-template", children }],
      }] });
      const compatibleDoc = navigationDoc([{ id: "navigation-title", type: "core/post-title" }]);
      expect(querySupportsClientNavigation(compatibleDoc.firstChild!, canvas.codec)).toBe(true);
      const incompatibleDoc = navigationDoc([{ id: "unknown", type: "vendor/unknown" }]);
      expect(querySupportsClientNavigation(incompatibleDoc.firstChild!, canvas.codec)).toBe(false);
      const syntheticDefinitions = new Map(canvas.codec.definitions);
      for (const name of ["core/list", "core/list-item"])
        syntheticDefinitions.set(name, { ...syntheticDefinitions.get(name)!, supports: { interactivity: true } });
      syntheticDefinitions.set("core/paragraph", { ...syntheticDefinitions.get("core/paragraph")!, supports: { interactivity: null } });
      const listDoc = navigationDoc([{ id: "navigation-list", type: "core/list", children: [{ id: "navigation-item", type: "core/list-item", attrs: { text: "Item" } }] }]);
      expect(querySupportsClientNavigation(listDoc.firstChild!, { ...canvas.codec, definitions: syntheticDefinitions })).toBe(true);
      let navigationState = EditorState.create({ doc: compatibleDoc, plugins: [history(), createQueryCompatibilityPlugin(canvas.codec, () => true)] });
      const result = navigationState.applyTransaction(navigationState.tr.replaceWith(0, navigationState.doc.content.size, incompatibleDoc.content));
      navigationState = result.state;
      expect(result.transactions).toHaveLength(2);
      expect(result.transactions[1]?.getMeta(queryCompatibilityKey)).toEqual({ reset: ["navigation-query"] });
      expect(queryCompatibilityKey.getState(navigationState)?.reset).toEqual(["navigation-query"]);
      expect(navigationState.doc.firstChild!.attrs.enhancedPagination).toBe(false);
      expect(undo(navigationState, tr => { navigationState = navigationState.apply(tr); })).toBe(true);
      expect(navigationState.doc.eq(compatibleDoc)).toBe(true);
      const initialState = EditorState.create({ doc: incompatibleDoc, plugins: [createQueryCompatibilityPlugin(canvas.codec, () => true)] });
      const checked = initialState.applyTransaction(initialState.tr.setMeta(queryCompatibilityKey, { check: true }));
      expect(checked.transactions).toHaveLength(2);
      expect(checked.state.doc.firstChild!.attrs.enhancedPagination).toBe(false);
      expect(checked.state.applyTransaction(checked.state.tr.setMeta(queryCompatibilityKey, { check: true })).transactions).toHaveLength(1);
      for (const [readOnly, bound] of [[true, false], [false, true]]) {
        const doc = navigationDoc([{ id: "unknown", type: "vendor/unknown" }], bound ? { enhancedPagination: { source: "vendor/binding" } } : undefined);
        const state = EditorState.create({ doc, plugins: [createQueryCompatibilityPlugin(canvas.codec, () => !readOnly)] });
        expect(state.applyTransaction(state.tr.setNodeAttribute(0, "search", "changed")).state.doc.firstChild!.attrs.enhancedPagination).toBe(true);
      }
      canvas.setTree({ v: 1, blocks: [] });
      expect(mountedStyles.every((style) => !style.isConnected)).toBe(true);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });
});
