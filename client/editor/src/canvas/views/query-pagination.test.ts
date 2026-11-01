import { readFileSync } from "node:fs";
import type { Block } from "@netpress/editor-sdk";
import { closeHistory, redo, undo } from "prosemirror-history";
import { expect, it } from "vitest";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createCanvas } from "../create";

const links = ["previous", "next"].map((kind): BlockDefinition => ({
  name: `core/query-pagination-${kind}`,
  title: kind === "previous" ? "上一页" : "下一页",
  category: "theme",
  icon: "arrow-right",
  attributes: { label: { type: "richtext" } },
  content: { kind: "inline", attribute: "label" },
  parent: ["core/query-pagination"],
  supports: { textColor: true, backgroundColor: true },
}));
const definitions: BlockDefinition[] = [
  ...CORE_BLOCKS,
  {
    name: "core/query",
    title: "循环查询",
    category: "theme",
    icon: "loop",
    attributes: {},
    content: { kind: "blocks" },
  },
  {
    name: "core/query-pagination",
    title: "分页",
    category: "theme",
    icon: "more",
    attributes: {
      paginationArrow: { type: "enum", values: ["none", "arrow", "chevron"], default: "none" },
      showLabel: { type: "boolean", default: true },
    },
    content: {
      kind: "blocks",
      allowed: [
        "core/query-pagination-previous",
        "core/query-pagination-numbers",
        "core/query-pagination-next",
      ],
    },
    parent: ["core/query"],
    supports: { textColor: true, backgroundColor: true, anchor: true },
  },
  ...links,
  {
    name: "core/query-pagination-numbers",
    title: "页码",
    category: "theme",
    icon: "more",
    attributes: { midSize: { type: "integer", min: 0, max: 5, default: 2 } },
    content: { kind: "none" },
    parent: ["core/query-pagination"],
  },
  {
    name: "core/query-no-results",
    title: "无结果",
    category: "theme",
    icon: "search",
    attributes: {},
    content: { kind: "blocks" },
    parent: ["core/query"],
    supports: { anchor: true },
  },
];

it("分页从占位到富文本编辑，父箭头即时更新并可撤销，页码示例与无结果内容往返保留", () => {
  const host = document.createElement("div");
  const style = document.createElement("style");
  style.textContent = readFileSync("src/canvas/views/query-pagination.css", "utf8");
  document.head.append(style);
  document.body.append(host);
  const children: Block[] = [
    {
      id: "paginate",
      type: "core/query-pagination",
      children: [
        { id: "previous", type: "core/query-pagination-previous" },
        { id: "numbers1", type: "core/query-pagination-numbers" },
        {
          id: "nextpage",
          type: "core/query-pagination-next",
          attrs: { label: "<strong>继续</strong><em>阅读</em>" },
        },
      ],
    },
    {
      id: "noresult",
      type: "core/query-no-results",
      children: [
        {
          id: "emptypar",
          type: "core/paragraph",
          attrs: {
            placeholder: "添加当查询返回无结果时所要显示的文本或区块。",
          },
        },
      ],
    },
  ];
  const canvas = createCanvas(host, {
    definitions,
    tree: { v: 1, blocks: [{ id: "queryone", type: "core/query", children }] },
  });
  const { view } = canvas;
  const pos = (id: string) => {
    let result = -1;
    view.state.doc.descendants((node, offset) => {
      if (node.attrs.id === id) result = offset;
    });
    return result;
  };
  const patch = (id: string, attrs: Record<string, unknown>) => {
    const offset = pos(id);
    view.dispatch(
      closeHistory(view.state.tr).setNodeMarkup(offset, undefined, {
        ...view.state.doc.nodeAt(offset)!.attrs,
        ...attrs,
      }),
    );
    view.dispatch(closeHistory(view.state.tr));
  };
  try {
    view.state.doc.check();
    expect(host.querySelector(".np-query-no-results > p")!.getAttribute("data-placeholder")).toBe(
      "添加当查询返回无结果时所要显示的文本或区块。",
    );
    const nav = host.querySelector<HTMLElement>('nav[aria-label="分页"]')!;
    const previous = host.querySelector<HTMLElement>('[role="textbox"][aria-label="上一页链接"]')!;
    const next = host.querySelector<HTMLElement>('[role="textbox"][aria-label="下一页链接"]')!;
    expect(previous.dataset.placeholder).toBe("上一页");
    expect(previous.classList.contains("is-empty")).toBe(true);
    expect(next.contentEditable).toBe("true");
    expect(next.innerHTML).toBe("<strong>继续</strong><em>阅读</em>");
    const arrows = [...nav.querySelectorAll<HTMLElement>(".np-query-pagination__arrow")];
    expect(arrows.every((arrow) => arrow.getAttribute("aria-hidden") === "true")).toBe(true);
    expect(getComputedStyle(arrows[0]!).display).toBe("none");
    patch("paginate", {
      paginationArrow: "arrow",
      showLabel: false,
      anchor: "pages",
      textColor: "accent",
      backgroundColor: "base",
    });
    expect(nav.id).toBe("pages");
    expect(nav.classList.contains("has-accent-color")).toBe(true);
    expect(nav.classList.contains("has-base-background-color")).toBe(true);
    expect(getComputedStyle(arrows[0]!).display).toBe("inline");
    expect(getComputedStyle(next).position).toBe("absolute");
    expect(next.hasAttribute("aria-hidden")).toBe(false);
    expect(host.querySelector('[aria-label="下一页链接"]')).toBe(next);
    patch("paginate", { paginationArrow: "chevron" });
    expect(getComputedStyle(arrows[1]!.querySelector(".npe-query-chevron")!).display).toBe(
      "inline",
    );
    expect(arrows[1]!.querySelector(".npe-query-chevron")!.textContent).toBe("»");
    patch("paginate", { paginationArrow: "none" });
    expect(getComputedStyle(next).position).not.toBe("absolute");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(nav.dataset.paginationArrow).toBe("chevron");
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(nav.dataset.paginationArrow).toBe("none");

    const pages = () => [...nav.querySelectorAll(".page-numbers")].map((page) => page.textContent);
    expect(pages()).toEqual(["1", "2", "3", "4", "5", "...", "7"]);
    expect(nav.querySelector('[aria-current="page"]')!.textContent).toBe("3");
    for (const size of [3, 0, 5]) {
      patch("numbers1", { midSize: size });
      expect(pages()).toEqual([
        ...Array.from({ length: size * 2 + 1 }, (_, index) => String(index + 1)),
        "...",
        String(size * 2 + 3),
      ]);
      expect(nav.querySelector('[aria-current="page"]')!.textContent).toBe(String(size + 1));
    }
    const beforeClick = canvas.getTree();
    const location = window.location.href;
    nav.querySelector<HTMLElement>(".page-numbers")!.click();
    expect(canvas.getTree()).toEqual(beforeClick);
    expect(window.location.href).toBe(location);

    view.dispatch(closeHistory(view.state.tr).insertText("上一组", pos("previous") + 1));
    expect(previous.classList.contains("is-empty")).toBe(false);
    view.dispatch(
      closeHistory(view.state.tr).insertText("没有文章，试试别的条件。", pos("emptypar") + 1),
    );
    expect(host.querySelector(".np-query-no-results p")!.textContent).toBe(
      "没有文章，试试别的条件。",
    );
    expect(host.querySelector(".np-query-no-results")!.hasAttribute("hidden")).toBe(false);
    const saved = canvas.getTree();
    const pagination = saved.blocks[0]!.children![0]!;
    expect(pagination.children![0]!.attrs!.label).toBe("上一组");
    expect(pagination.children![2]!.attrs!.label).toBe("<strong>继续</strong><em>阅读</em>");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(host.querySelector(".np-query-no-results p")!.textContent).toBe("");
    expect(redo(view.state, view.dispatch)).toBe(true);
    canvas.setTree(saved);
    expect(canvas.getTree()).toEqual(saved);
    view.state.doc.check();
  } finally {
    canvas.destroy();
    host.remove();
    style.remove();
  }
});
