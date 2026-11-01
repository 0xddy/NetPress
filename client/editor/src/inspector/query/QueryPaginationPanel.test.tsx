import { render } from "preact";
import { act } from "preact/test-utils";
import { NodeSelection } from "prosemirror-state";
import { redo, undo } from "prosemirror-history";
import { expect, it } from "vitest";
import { createCanvas } from "../../canvas/create";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createStore } from "../../ui/store";
import { BlockPanel } from "../BlockPanel";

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
    description: "如果适用，显示下一组 / 上一组文章的分页导航。",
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
  ...["previous", "next"].map((kind): BlockDefinition => ({
    name: `core/query-pagination-${kind}`,
    title: kind === "previous" ? "上一页" : "下一页",
    category: "theme",
    icon: "arrow-right",
    attributes: {
      label: { type: "richtext", title: kind === "previous" ? "上一页链接" : "下一页链接" },
    },
    content: { kind: "inline", attribute: "label" },
    parent: ["core/query-pagination"],
    supports: { textColor: true, backgroundColor: true },
  })),
  {
    name: "core/query-pagination-numbers",
    title: "页码",
    description: "显示分页的页码列表",
    category: "theme",
    icon: "more",
    attributes: { midSize: { type: "integer", min: 0, max: 5, default: 2 } },
    content: { kind: "none" },
    parent: ["core/query-pagination"],
    supports: { textColor: true, backgroundColor: true },
  },
  {
    name: "core/query-no-results",
    title: "无结果",
    category: "theme",
    icon: "search",
    description: "包含在没有找到查询结果的时候用于渲染内容的区块元素。",
    attributes: {},
    content: { kind: "blocks" },
    parent: ["core/query"],
    supports: { textColor: true, backgroundColor: true, anchor: true },
  },
];

function field(root: HTMLElement, label: string): HTMLInputElement {
  const element = [...root.querySelectorAll<HTMLLabelElement>("label")].find(
    (item) => item.textContent === label,
  );
  if (!element) throw new Error(`未找到控件 ${label}`);
  return document.getElementById(element.htmlFor) as HTMLInputElement;
}

it("从分页侧栏切换箭头和标签、独立撤销并编辑页码，样式与高级保持分组", () => {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  const canvas = createCanvas(host, {
    definitions,
    tree: {
      v: 1,
      blocks: [
        {
          id: "queryone",
          type: "core/query",
          children: [
            {
              id: "paginate",
              type: "core/query-pagination",
              children: [
                { id: "previous", type: "core/query-pagination-previous" },
                { id: "numbers1", type: "core/query-pagination-numbers" },
                {
                  id: "nextpage",
                  type: "core/query-pagination-next",
                  attrs: { label: "<em>继续阅读</em>" },
                },
              ],
            },
            {
              id: "noresult",
              type: "core/query-no-results",
              children: [{ id: "emptypar", type: "core/paragraph" }],
            },
          ],
        },
      ],
    },
  });
  const store = createStore(canvas, null);
  const { view } = canvas;
  view.setProps({
    dispatchTransaction(transaction) {
      view.updateState(view.state.apply(transaction));
      store.notify(transaction);
    },
  });
  const pos = (id: string) => {
    let result = -1;
    view.state.doc.descendants((node, offset) => {
      if (node.attrs.id === id) result = offset;
    });
    return result;
  };
  const select = (id: string) =>
    act(() =>
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos(id)))),
    );
  const click = (element: HTMLElement) => act(() => element.click());
  const tab = (label: string) =>
    [...ui.querySelectorAll<HTMLElement>('[role="tab"]')].find(
      (element) => element.getAttribute("aria-label") === label,
    )!;
  const reset = () => {
    click(ui.querySelector<HTMLElement>('[aria-label="设置 选项"]')!);
    const item = [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')].find(
      (element) => element.textContent === "重置全部",
    )!;
    click(item);
  };
  const attrs = (id: string) => view.state.doc.nodeAt(pos(id))!.attrs;
  try {
    select("paginate");
    act(() => render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, ui));
    for (const label of ["设置", "样式"]) {
      expect(tab(label).querySelector('svg[aria-hidden="true"]')).not.toBeNull();
      expect(tab(label).textContent).toBe("");
    }
    const settings = ui.querySelector('section[aria-label="设置"]')!;
    expect(settings.querySelector("h2")!.textContent).toBe("设置");
    expect(settings.querySelector("summary, .npe-c-panel")).toBeNull();
    expect(ui.textContent).toContain("如果适用，显示下一组 / 上一组文章的分页导航。");
    expect(ui.querySelector('[role="radiogroup"] legend')!.textContent).toBe("箭");
    expect(
      [...ui.querySelectorAll('input[type="radio"]')].map((element) =>
        element.getAttribute("value"),
      ),
    ).toEqual(["none", "arrow", "chevron"]);
    expect(field(ui, "无").checked).toBe(true);
    expect(ui.querySelector('input[type="checkbox"]')).toBeNull();
    expect(ui.textContent).toContain("附加到下一页和上一页链接的装饰箭头。");
    click(field(ui, "箭"));
    expect(field(ui, "显示标签文本").checked).toBe(true);
    click(field(ui, "显示标签文本"));
    reset();
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "none", showLabel: true });
    act(() => {
      undo(view.state, view.dispatch);
    });
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "arrow", showLabel: false });
    act(() => {
      redo(view.state, view.dispatch);
    });
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "none", showLabel: true });
    click(field(ui, "箭"));
    expect(ui.textContent).toContain("使标签文字描述可见，例如「下一页」。");
    click(field(ui, "显示标签文本"));
    expect(attrs("paginate").showLabel).toBe(false);
    act(() => {
      expect(undo(view.state, view.dispatch)).toBe(true);
    });
    expect(attrs("paginate").paginationArrow).toBe("arrow");
    expect(field(ui, "显示标签文本").checked).toBe(true);
    act(() => {
      expect(redo(view.state, view.dispatch)).toBe(true);
    });
    click(field(ui, "> 形箭头"));
    expect(attrs("paginate").showLabel).toBe(false);
    expect(host.querySelector<HTMLElement>(".np-query-pagination")!.dataset.paginationArrow).toBe(
      "chevron",
    );
    click(field(ui, "无"));
    expect(ui.querySelector('input[type="checkbox"]')).toBeNull();
    expect(attrs("paginate").showLabel).toBe(true);
    act(() => {
      undo(view.state, view.dispatch);
    });
    expect(attrs("paginate").paginationArrow).toBe("chevron");
    expect(field(ui, "显示标签文本").checked).toBe(false);
    act(() => {
      redo(view.state, view.dispatch);
    });
    expect(attrs("paginate").paginationArrow).toBe("none");
    expect(attrs("paginate").showLabel).toBe(true);
    click(field(ui, "箭"));
    expect(field(ui, "显示标签文本").checked).toBe(true);
    click(tab("样式"));
    expect(tab("样式").getAttribute("aria-selected")).toBe("true");
    expect(ui.textContent).toContain("颜色");
    expect(ui.textContent).not.toContain("高级");
    click(tab("设置"));
    expect(ui.textContent).toContain("高级");
    expect(ui.textContent).not.toContain("颜色");
    const settingsTab = tab("设置");
    act(() => {
      settingsTab.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    });
    expect(document.activeElement).toBe(tab("样式"));

    select("numbers1");
    expect(ui.textContent).toContain("显示分页的页码列表");
    const slider = field(ui, "链接数");
    expect(ui.querySelector('input[type="number"]')).toBeNull();
    expect(slider.parentElement!.classList.contains("npe-sb-field")).toBe(true);
    expect(slider.type).toBe("range");
    expect([slider.min, slider.max, slider.step, slider.value]).toEqual(["0", "5", "1", "2"]);
    const help = document.getElementById(slider.getAttribute("aria-describedby")!)!;
    expect(help.textContent).toBe(
      "指定当前页码之前和之后可以显示的链接数。指向第一页、当前页和最后一页的链接始终可见。",
    );
    for (const value of ["3", "0", "5"]) {
      act(() => {
        slider.value = value;
        slider.dispatchEvent(new Event("input", { bubbles: true }));
      });
      expect(attrs("numbers1").midSize).toBe(Number(value));
      expect(host.querySelector('[aria-current="page"]')!.textContent).toBe(
        String(Number(value) + 1),
      );
    }
    act(() => {
      undo(view.state, view.dispatch);
    });
    expect(slider.value).toBe("0");
    act(() => {
      redo(view.state, view.dispatch);
    });
    expect(slider.value).toBe("5");
    reset();
    expect(slider.value).toBe("2");
    expect(host.querySelector('[aria-current="page"]')!.textContent).toBe("3");
    act(() => {
      undo(view.state, view.dispatch);
    });
    expect(slider.value).toBe("5");
    act(() => {
      redo(view.state, view.dispatch);
    });
    expect(slider.value).toBe("2");
    for (const id of ["previous", "nextpage", "noresult"]) {
      select(id);
      expect(ui.querySelector('[role="tablist"]')).toBeNull();
      expect(ui.querySelector('input[type="range"]')).toBeNull();
      expect(ui.querySelector("textarea")).toBeNull();
      expect(ui.textContent).toContain("颜色");
      expect(ui.textContent).toContain("高级");
    }
    expect(ui.textContent).toContain("包含在没有找到查询结果的时候用于渲染内容的区块元素。");
    const saved = canvas.getTree();
    expect(saved.blocks[0]!.children![0]!.children![2]!.attrs!.label).toBe("<em>继续阅读</em>");
    canvas.setTree(saved);
    expect(canvas.getTree()).toEqual(saved);
  } finally {
    act(() => render(null, ui));
    canvas.destroy();
    host.remove();
    ui.remove();
  }
});
