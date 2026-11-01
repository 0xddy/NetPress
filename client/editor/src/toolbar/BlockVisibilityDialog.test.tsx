import { setTranslations } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { AppContext, type AppServices } from "../app/services";
import { createCanvas } from "../canvas/create";
import { blockVisibility } from "../canvas/visibility";
import { CORE_BLOCKS } from "../schema/definitions";
import { VISIBILITY_ATTR } from "../schema/schema";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { BlockVisibilityDialog } from "./BlockVisibilityDialog";

let cleanup = () => {};
afterEach(() => {
  cleanup();
  setTranslations(undefined);
  vi.restoreAllMocks();
});

function setup() {
  const host = document.createElement("div");
  const root = document.createElement("div");
  const opener = document.createElement("button");
  opener.textContent = "隐藏";
  const row = document.createElement("div");
  row.tabIndex = 0;
  row.setAttribute("role", "treeitem");
  document.body.append(host, root, opener, row);
  const futureVisibility = {
    viewport: { desktop: false, tablet: true, watch: false, wide: true },
    rule: { audience: "member" },
  };
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS.map((definition) =>
      definition.name === "core/image"
        ? { ...definition, supports: { ...definition.supports, visibility: false } }
        : definition,
    ),
    tree: {
      v: 1,
      blocks: [
        { id: "a", type: "core/paragraph", attrs: { text: "正文" } },
        { id: "b", type: "core/heading", attrs: { text: "第二节", level: 3 } },
        {
          id: "metadata",
          type: "core/paragraph",
          name: "保留名称",
          visibility: futureVisibility,
          attrs: { text: "扩展", lock: { move: true }, custom: { preserved: true } },
          bindings: { text: { source: "custom/source", args: { key: "value" } } },
          ignoredHookedBlocks: ["custom/hook"],
        },
        { id: "visible", type: "core/paragraph", visibility: { viewport: { desktop: true } } },
        { id: "omitted", type: "core/paragraph", visibility: false },
        { id: "disabled", type: "core/image" },
        { id: "unknown", type: "missing/card", visibility: false },
      ],
    },
  });
  const store = createStore(canvas, null);
  canvas.view.setProps({
    dispatchTransaction(transaction) {
      canvas.view.updateState(canvas.view.state.apply(transaction));
      store.notify(transaction);
    },
  });
  const announce = vi.fn();
  const app = { store, announce } as unknown as AppServices;
  const onClose = vi.fn(() => renderApp(null));
  const renderApp = (ids: string | readonly string[] | null) => {
    render(
      <AppContext.Provider value={app}>
        {ids !== null && (
          <BlockVisibilityDialog
            store={store}
            blockIds={typeof ids === "string" ? [ids] : ids}
            onClose={onClose}
          />
        )}
      </AppContext.Provider>,
      root,
    );
  };
  const find = (id: string) => {
    let found = -1;
    canvas.view.state.doc.descendants((node, pos) => {
      if (node.attrs.id === id) found = pos;
    });
    expect(found).toBeGreaterThanOrEqual(0);
    return { pos: found, node: canvas.view.state.doc.nodeAt(found)! };
  };
  const open = async (ids: string | readonly string[] = "a", target: HTMLElement = opener) => {
    target.focus();
    await act(() => renderApp(ids));
  };
  cleanup = () => {
    render(null, root);
    canvas.destroy();
    host.remove();
    root.remove();
    opener.remove();
    row.remove();
  };
  return { canvas, opener, row, announce, onClose, find, open, renderApp };
}

const dialog = () => document.querySelector<HTMLElement>('.npe-block-visibility[role="dialog"]');
const checkboxes = () => [
  ...dialog()!.querySelectorAll<HTMLInputElement>('input[type="checkbox"]'),
];
const button = (label: string) =>
  [...dialog()!.querySelectorAll<HTMLButtonElement>("button")].find(
    (element) => element.textContent === label,
  )!;
const click = (element: HTMLElement) => act(() => element.click());

it("同一篇文章完成可见性取消、设备与完全省略切换、独立撤销、焦点恢复及能力禁用和目标删除", async () => {
  const { canvas, opener, row, announce, onClose, find, open, renderApp } = setup();
  const { view, schema, codec } = canvas;
  const focus = vi.spyOn(view, "focus");
  await open();
  const before = view.state.doc;
  expect(document.activeElement).toBe(dialog());
  expect(dialog()!.getAttribute("aria-label")).toBe("隐藏区块");
  expect(dialog()!.querySelector("legend")!.textContent).toBe("选择要隐藏该区块的视口大小。");
  expect(checkboxes().map((input) => input.labels?.[0]?.textContent)).toEqual([
    "从已发布的内容中省略",
    "在 桌面端 上隐藏",
    "在 平板电脑 上隐藏",
    "在 移动端 上隐藏",
  ]);
  expect(checkboxes().map((input) => input.checked)).toEqual([false, false, false, false]);
  expect(dialog()!.querySelectorAll(".npe-block-visibility__device > svg")).toHaveLength(3);
  expect(dialog()!.querySelector(".npe-block-visibility__description")).toBeNull();
  expect(button("应用").disabled).toBe(true);
  await click(button("应用"));
  expect(onClose).not.toHaveBeenCalled();
  await click(checkboxes()[1]!);
  expect(button("应用").disabled).toBe(false);
  expect(dialog()!.querySelector(".npe-block-visibility__description")!.textContent).toBe(
    "区块将根据所选视口隐藏。它将包含在前端发布的标记中。您可以通过列表视图（Shift+Alt+O）重新配置。",
  );
  expect(dialog()!.querySelector(".npe-block-visibility__description strong")!.textContent).toBe(
    "包含在前端发布的标记中",
  );
  await click(checkboxes()[1]!);
  expect(button("应用").disabled).toBe(true);
  await click(checkboxes()[2]!);
  await click(button("取消"));
  expect(view.state.doc).toBe(before);
  expect(announce).not.toHaveBeenCalled();
  expect(document.activeElement).toBe(opener);

  await open();
  await click(checkboxes()[1]!);
  // 位置和当前选区改变，应用仍追踪打开时的稳定 ID。
  await act(() => {
    view.dispatch(view.state.tr.insert(0, schema.nodes.core_paragraph!.create({ id: "prefix" })));
    view.dispatch(view.state.tr.insertText("前", find("a").pos + 1));
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, find("b").pos)));
  });
  await click(button("应用"));
  expect(dialog()).toBeNull();
  expect(document.activeElement).toBe(opener);
  expect(blockVisibility(find("a").node)).toEqual({ viewport: { desktop: false } });
  expect(blockVisibility(find("b").node)).toBeNull();
  expect(announce).toHaveBeenLastCalledWith(
    "区块可见性设置已更新。您可以通过列表视图（Shift+Alt+O）访问它们。",
  );
  await act(() => {
    view.dispatch(view.state.tr.insertText("后", find("a").pos + 1));
    expect(undo(view.state, view.dispatch)).toBe(true);
  });
  expect(find("a").node.textContent).toBe("前正文");
  expect(blockVisibility(find("a").node)).toEqual({ viewport: { desktop: false } });
  await act(() => {
    expect(undo(view.state, view.dispatch)).toBe(true);
  });
  expect(blockVisibility(find("a").node)).toBeNull();
  expect(find("a").node.textContent).toBe("前正文");
  await act(() => {
    expect(redo(view.state, view.dispatch)).toBe(true);
  });

  await open("a", row);
  expect(button("应用").disabled).toBe(true);
  await click(checkboxes()[0]!);
  expect(checkboxes()).toHaveLength(1);
  expect(dialog()!.querySelector(".npe-block-visibility__description")!.textContent).toBe(
    "区块将在编辑器中隐藏，并从前端发布的标记中省略。您可以通过列表视图（Shift+Alt+O）重新配置。",
  );
  await click(checkboxes()[0]!);
  expect(checkboxes().map((input) => input.checked)).toEqual([false, false, false, false]);
  await click(button("应用"));
  expect(blockVisibility(find("a").node)).toBeNull();
  expect(document.activeElement).toBe(row);

  await open();
  for (const input of checkboxes().slice(1)) await click(input);
  await click(button("应用"));
  expect(blockVisibility(find("a").node)).toEqual({
    viewport: { desktop: false, tablet: false, mobile: false },
  });
  await open();
  expect(checkboxes().map((input) => input.checked)).toEqual([false, true, true, true]);
  await click(checkboxes()[0]!);
  await click(button("应用"));
  expect(blockVisibility(find("a").node)).toBe(false);
  expect(announce).toHaveBeenLastCalledWith(
    "区块已隐藏。您可以通过列表视图 (Shift+Alt+O) 访问它们。",
  );
  expect(document.activeElement).toBe(opener);
  await open("omitted");
  expect(checkboxes()).toHaveLength(1);
  expect(checkboxes()[0]!.checked).toBe(true);
  expect(button("应用").disabled).toBe(true);
  await click(checkboxes()[0]!);
  expect(checkboxes().every((input) => !input.checked)).toBe(true);
  await click(button("应用"));
  expect(blockVisibility(find("omitted").node)).toBeNull();

  // 显式 true 是可见状态，重新编辑时清掉已知设备的冗余 true。
  await open("visible");
  expect(checkboxes().every((input) => !input.checked)).toBe(true);
  expect(button("应用").disabled).toBe(true);
  await click(checkboxes()[2]!);
  await click(button("应用"));
  expect(blockVisibility(find("visible").node)).toEqual({ viewport: { tablet: false } });
  await open("visible");
  await click(checkboxes()[2]!);
  await click(button("应用"));
  expect(blockVisibility(find("visible").node)).toBeNull();

  const metadataBefore = docToTree(codec, view.state.doc).blocks.find(
    (block) => block.id === "metadata",
  )!;
  await open("metadata");
  expect(checkboxes().map((input) => input.checked)).toEqual([false, true, false, false]);
  await click(checkboxes()[1]!);
  await click(button("应用"));
  const preserved = { viewport: { watch: false, wide: true }, rule: { audience: "member" } };
  expect(blockVisibility(find("metadata").node)).toEqual(preserved);
  expect(docToTree(codec, view.state.doc).blocks.find((block) => block.id === "metadata")).toEqual({
    ...metadataBefore,
    visibility: preserved,
  });
  // 未知顶层字段也必须在清空最后一个已知设备时保留。
  await act(() => {
    view.dispatch(
      view.state.tr.setNodeAttribute(find("metadata").pos, VISIBILITY_ATTR, {
        viewport: { mobile: false },
        rule: { audience: "member" },
      }),
    );
  });
  await open("metadata");
  await click(checkboxes()[3]!);
  await click(button("应用"));
  expect(blockVisibility(find("metadata").node)).toEqual({ rule: { audience: "member" } });

  // 同一弹窗切换目标时不把未保存草稿带到新块。
  await open("b");
  await click(checkboxes()[1]!);
  await act(() => renderApp("visible"));
  expect(checkboxes().every((input) => !input.checked)).toBe(true);
  expect(button("应用").disabled).toBe(true);
  await click(button("取消"));
  expect(document.activeElement).toBe(opener);

  await open(["b", "visible"], row);
  expect(dialog()!.querySelector("legend")!.textContent).toBe("选择要隐藏所选区块的视口大小。");
  expect(dialog()!.querySelector(".npe-block-visibility__description")).toBeNull();
  expect(button("应用").disabled).toBe(true);
  await click(checkboxes()[0]!);
  expect(checkboxes()).toHaveLength(1);
  expect(dialog()!.querySelector(".npe-block-visibility__description")).toBeNull();
  await click(button("应用"));
  expect(blockVisibility(find("b").node)).toBe(false);
  expect(blockVisibility(find("visible").node)).toBe(false);
  expect(document.activeElement).toBe(row);
  await open(["b", "visible"]);
  expect(button("应用").disabled).toBe(true);
  expect(dialog()!.querySelector(".npe-block-visibility__description")).toBeNull();
  await click(checkboxes()[0]!);
  await click(button("应用"));
  expect(blockVisibility(find("b").node)).toBeNull();
  expect(blockVisibility(find("visible").node)).toBeNull();

  const firstVisibility = { viewport: { watch: false }, rule: { audience: "member" } };
  const secondVisibility = {
    viewport: { desktop: false, wide: true },
    rule: { audience: "staff" },
  };
  await act(() => {
    view.dispatch(
      view.state.tr
        .setNodeAttribute(find("metadata").pos, VISIBILITY_ATTR, firstVisibility)
        .setNodeAttribute(find("b").pos, VISIBILITY_ATTR, secondVisibility),
    );
  });
  await open(["metadata", "b"]);
  expect(checkboxes()[1]!.checked).toBe(false);
  expect(checkboxes()[1]!.indeterminate).toBe(true);
  expect(checkboxes()[1]!.getAttribute("aria-checked")).toBe("mixed");
  expect(button("应用").disabled).toBe(true);
  expect(dialog()!.querySelector(".npe-block-visibility__description")!.textContent).toBe(
    "所选区块具有不同的可见性设置。当设置不同时，复选框显示不确定状态。",
  );
  // 未触碰的 mixed 归一为未选，各块的未知设备与元数据仍分别保留。
  await click(checkboxes()[3]!);
  expect(checkboxes()[1]!.indeterminate).toBe(true);
  await click(button("应用"));
  expect(blockVisibility(find("metadata").node)).toEqual({
    ...firstVisibility,
    viewport: { watch: false, mobile: false },
  });
  expect(blockVisibility(find("b").node)).toEqual({
    ...secondVisibility,
    viewport: { wide: true, mobile: false },
  });
  await act(() => {
    expect(undo(view.state, view.dispatch)).toBe(true);
  });
  expect(blockVisibility(find("metadata").node)).toEqual(firstVisibility);
  expect(blockVisibility(find("b").node)).toEqual(secondVisibility);
  await open(["metadata", "b"]);
  await click(checkboxes()[1]!);
  expect(checkboxes()[1]!.checked).toBe(true);
  expect(checkboxes()[1]!.indeterminate).toBe(false);
  expect(dialog()!.querySelector(".npe-block-visibility__description")).toBeNull();
  await click(button("取消"));
  expect(blockVisibility(find("metadata").node)).toEqual(firstVisibility);
  expect(blockVisibility(find("b").node)).toEqual(secondVisibility);
  await act(() => {
    expect(redo(view.state, view.dispatch)).toBe(true);
  });
  await open(["metadata", "b"]);
  expect(checkboxes().map((input) => input.checked)).toEqual([false, false, false, true]);
  expect(dialog()!.querySelector(".npe-block-visibility__description")).toBeNull();
  expect(button("应用").disabled).toBe(true);
  await click(button("取消"));

  await open(["a", "metadata"]);
  expect(checkboxes()[0]!.checked).toBe(false);
  expect(checkboxes()[0]!.indeterminate).toBe(true);
  await click(checkboxes()[0]!);
  expect(checkboxes()).toHaveLength(1);
  expect(checkboxes()[0]!.checked).toBe(true);
  expect(checkboxes()[0]!.indeterminate).toBe(false);
  expect(dialog()!.querySelector(".npe-block-visibility__description")).toBeNull();
  await click(checkboxes()[0]!);
  expect(checkboxes().every((input) => !input.checked && !input.indeterminate)).toBe(true);
  await click(button("取消"));

  // 部分目标删除或不支持时，剩余目标仍可一次应用。
  await open(["visible", "omitted", "disabled", "unknown"]);
  await click(checkboxes()[2]!);
  await act(() => {
    const { pos, node } = find("omitted");
    view.dispatch(view.state.tr.delete(pos, pos + node.nodeSize));
  });
  expect(dialog()).not.toBeNull();
  expect(button("应用").disabled).toBe(false);
  await click(button("应用"));
  expect(blockVisibility(find("visible").node)).toEqual({ viewport: { tablet: false } });
  expect(blockVisibility(find("disabled").node)).toBeNull();
  expect(blockVisibility(find("unknown").node)).toBe(false);
  expect(document.activeElement).toBe(opener);

  const savedCount = announce.mock.calls.length;
  const closeCount = onClose.mock.calls.length;
  await open("missing");
  await open("disabled");
  await open("unknown");
  expect(dialog()).toBeNull();
  expect(onClose).toHaveBeenCalledTimes(closeCount + 3);
  expect(document.activeElement).toBe(opener);
  await open("b");
  await click(checkboxes()[1]!);
  await act(() => {
    const { pos, node } = find("b");
    view.dispatch(
      view.state.tr.replaceWith(
        pos,
        pos + node.nodeSize,
        schema.nodes.core_image!.create({ id: "b" }),
      ),
    );
  });
  expect(dialog()).toBeNull();
  expect(onClose).toHaveBeenCalledTimes(closeCount + 4);
  expect(document.activeElement).toBe(opener);
  await open("prefix");
  await click(checkboxes()[0]!);
  await act(() => {
    const { pos, node } = find("prefix");
    view.dispatch(view.state.tr.delete(pos, pos + node.nodeSize));
  });
  expect(dialog()).toBeNull();
  expect(onClose).toHaveBeenCalledTimes(closeCount + 5);
  expect(document.activeElement).toBe(opener);
  expect(announce).toHaveBeenCalledTimes(savedCount);
  expect(focus).not.toHaveBeenCalled();

  // 完整句子携带强调标记交给翻译，英文按译文中的位置渲染 strong。
  setTranslations({
    locale: "en-US",
    domains: {
      netpress: {
        messages: {
          "BlockVisibilityDialog.BlockWillBeHiddenAccordingToTheSelectedViewportsIt":
            "Block will be hidden according to the selected viewports. It will be <strong>included in the published markup on the frontend</strong>. You can configure it again by selecting it in the List View (Shift+Alt+O).",
        },
      },
    },
  });
  await open("visible");
  expect(dialog()!.querySelector(".npe-block-visibility__description strong")!.textContent).toBe(
    "included in the published markup on the frontend",
  );
  expect(dialog()!.querySelector(".npe-block-visibility__description")!.textContent).toBe(
    "Block will be hidden according to the selected viewports. It will be included in the published markup on the frontend. You can configure it again by selecting it in the List View (Shift+Alt+O).",
  );
  await click(button("取消"));
});
