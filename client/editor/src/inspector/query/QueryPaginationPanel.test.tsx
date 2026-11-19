import { __, sprintf } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { NodeSelection } from "prosemirror-state";
import { redo, undo } from "prosemirror-history";
import { expect, it } from "vitest";
import { canInsertAt, setBlockAttrs } from "../../canvas/blocks";
import { createCanvas } from "../../canvas/create";
import { CORE_BLOCKS } from "../../schema/definitions";
import { BINDINGS_ATTR } from "../../schema/schema";
import { createStore } from "../../ui/store";
import { BlockPanel } from "../BlockPanel";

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
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "queryone",
          type: "core/query",
          children: [
            {
              id: "loopgroup",
              type: "core/group",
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
        { id: "outside", type: "core/group", children: [] },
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
  const settingsOptions = () => ui.querySelector<HTMLElement>('[aria-label="设置 选项"]')!;
  const menuItem = (label: string) =>
    [
      ...document.querySelectorAll<HTMLButtonElement>(
        '[role="menuitem"], [role="menuitemcheckbox"]',
      ),
    ].find((element) => (element.getAttribute("aria-label") ?? element.textContent) === label);
  const reset = (label = "重置全部") => {
    click(settingsOptions());
    click(menuItem(label)!);
  };
  const attrs = (id: string) => view.state.doc.nodeAt(pos(id))!.attrs;
  try {
    for (const name of ["core_query_pagination", "core_query_no_results", "core_post_template"]) {
      const type = view.state.schema.nodes[name]!;
      expect(canInsertAt(view.state, pos("loopgroup") + 1, type)).toBe(true);
      expect(canInsertAt(view.state, pos("outside") + 1, type)).toBe(false);
    }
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
    click(settingsOptions());
    const paginationArrowLabel = __("QueryPaginationPanel.PaginationArrow");
    const defaultArrow = menuItem(paginationArrowLabel)!;
    expect(defaultArrow.getAttribute("aria-disabled")).toBe("true");
    expect(defaultArrow.getAttribute("aria-checked")).toBe("true");
    expect(defaultArrow.disabled).toBe(false);
    expect(menuItem("显示文字")).toBeUndefined();
    const defaultResetAll = menuItem("重置全部")!;
    expect(defaultResetAll.getAttribute("aria-disabled")).toBe("true");
    click(defaultArrow);
    click(defaultResetAll);
    expect(settingsOptions().getAttribute("aria-expanded")).toBe("true");
    expect(undo(view.state)).toBe(false);
    click(settingsOptions());
    click(field(ui, "箭"));
    const labelSwitch = field(ui, "显示标签文本");
    expect(labelSwitch.getAttribute("role")).toBe("switch");
    expect(labelSwitch.checked).toBe(true);
    click(settingsOptions());
    expect(menuItem("显示文字")!.getAttribute("aria-disabled")).toBe("true");
    click(settingsOptions());
    click(field(ui, "显示标签文本"));
    reset("重置 显示文字");
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "arrow", showLabel: true });
    act(() => {
      undo(view.state, view.dispatch);
    });
    reset(sprintf(__("DimensionsPanel.Reset"), paginationArrowLabel));
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "none", showLabel: true });
    expect(ui.querySelector('input[type="checkbox"]')).toBeNull();
    act(() => {
      undo(view.state, view.dispatch);
    });
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "arrow", showLabel: false });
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
    click(field(ui, "显示标签文本"));
    act(() => {
      view.dispatch(
        view.state.tr.setNodeAttribute(pos("paginate"), BINDINGS_ATTR, {
          showLabel: { source: "test" },
        }),
      );
    });
    expect(field(ui, "显示标签文本").disabled).toBe(true);
    click(field(ui, "无"));
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "none", showLabel: false });
    click(field(ui, "箭"));
    reset(sprintf(__("DimensionsPanel.Reset"), paginationArrowLabel));
    expect(attrs("paginate")).toMatchObject({ paginationArrow: "none", showLabel: false });
    act(() => {
      view.dispatch(view.state.tr.setNodeAttribute(pos("paginate"), BINDINGS_ATTR, null));
    });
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

    const children = view.state.doc.nodeAt(pos("paginate"))!.content;
    const removeChild = (id: string) => {
      const from = pos(id);
      const to = from + view.state.doc.nodeAt(from)!.nodeSize;
      act(() => view.dispatch(view.state.tr.delete(from, to)));
    };
    removeChild("previous");
    expect(tab("样式").getAttribute("aria-selected")).toBe("true");
    removeChild("nextpage");
    expect(ui.querySelector('[role="tablist"], section[aria-label="设置"]')).toBeNull();
    expect(ui.querySelector('input[value="chevron"]')).toBeNull();
    for (const label of [
      __("BlockPanel.Typography"),
      __("Supports.Background"),
      __("LayoutPanel.Layout"),
      __("Elements.Title"),
      __("QueryPanel.Advanced"),
    ]) {
      expect(ui.textContent).toContain(label);
    }
    act(() => {
      const from = pos("numbers1");
      const to = from + view.state.doc.nodeAt(from)!.nodeSize;
      view.dispatch(view.state.tr.replaceWith(from, to, children));
    });
    expect(tab("设置").getAttribute("aria-selected")).toBe("true");
    expect(field(ui, "无").checked).toBe(true);

    select("numbers1");
    expect(ui.textContent).toContain("显示分页的页码列表");
    const slider = field(ui, "链接数");
    expect(ui.querySelector('input[type="number"]')).toBeNull();
    expect(slider.parentElement!.classList.contains("npe-sb-field")).toBe(true);
    expect(slider.type).toBe("range");
    expect([slider.min, slider.max, slider.step, slider.value]).toEqual(["0", "5", "1", "2"]);
    click(settingsOptions());
    expect(menuItem("链接数")!.getAttribute("aria-disabled")).toBe("true");
    expect(menuItem("重置全部")!.getAttribute("aria-disabled")).toBe("true");
    click(settingsOptions());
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
    reset("重置 链接数");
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
      expect(ui.textContent).toContain(id === "noresult" ? "链接" : "颜色");
      expect(ui.textContent).toContain("高级");
    }
    expect(ui.textContent).toContain("包含在没有找到查询结果的时候用于渲染内容的区块元素。");
    act(() => {
      expect(setBlockAttrs({ anchor: "no-posts" })(view.state, view.dispatch, view)).toBe(true);
    });
    expect(attrs("noresult").anchor).toBe("no-posts");
    const saved = canvas.getTree();
    expect(saved.blocks[0]!.children![0]!.children![0]!.children![2]!.attrs!.label).toBe("<em>继续阅读</em>");
    canvas.setTree(saved);
    expect(canvas.getTree()).toEqual(saved);
  } finally {
    act(() => render(null, ui));
    canvas.destroy();
    host.remove();
    ui.remove();
  }
});
