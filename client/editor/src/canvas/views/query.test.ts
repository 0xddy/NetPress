import type { Block, PreviewResult } from "@netpress/editor-sdk";
import { undo } from "prosemirror-history";
import { describe, expect, it, vi } from "vitest";
import { createModuleRegistry } from "../../plugins/modules";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createCanvas } from "../create";
import { queryContext } from "../query";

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
    },
    content: { kind: "blocks" },
  },
  {
    name: "core/post-template",
    title: "文章模板",
    category: "theme",
    icon: "posts",
    attributes: {},
    content: { kind: "blocks" },
    parent: ["core/query"],
  },
  {
    name: "core/post-title",
    title: "标题",
    category: "theme",
    icon: "heading",
    attributes: { level: { type: "integer", default: 2 } },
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
        return `<${tag}>${parentName}</${tag}>`;
      }
      const names =
        block.attrs?.search === "none"
          ? []
          : parentName
            ? [`${parentName} child`]
            : block.attrs?.order === "desc"
              ? ["Beta", "Alpha"]
              : ["Alpha", "Beta"];
      return `<div class="np-query"><ul class="np-post-template">${names.map((name) => `<li class="np-post-template__item">${(block.children?.[0]?.children ?? []).map((child) => markup(child, name)).join("")}</li>`).join("")}</ul></div>`;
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
      expect(queryContext(view.state, 2)?.index).toBe(0);
      expect(styles()?.textContent).toBe("ul{order:2}");
      expect(undo(view.state, view.dispatch)).toBe(true);
      await vi.waitFor(() => expect(activeTitle()).toBe("Alpha"));

      change({ search: "slow" });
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
      canvas.setTree({ v: 1, blocks: [] });
      expect(mountedStyles.every((style) => !style.isConnected)).toBe(true);
    } finally {
      canvas.destroy();
      host.remove();
    }
  });
});
