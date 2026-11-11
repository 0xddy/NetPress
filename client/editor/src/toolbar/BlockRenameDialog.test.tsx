import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { Breadcrumb } from "../app/footer/Breadcrumb";
import { AppContext, type AppServices } from "../app/services";
import { createCanvas } from "../canvas/create";
import { lockAt } from "../canvas/locks";
import { blockName } from "../canvas/names";
import { BlockPanel } from "../inspector/BlockPanel";
import { rowLabel } from "../list-view/labels";
import { CORE_BLOCKS } from "../schema/definitions";
import { NAME_ATTR } from "../schema/schema";
import { createStore } from "../ui/store";
import { BlockRenameDialog } from "./BlockRenameDialog";

let cleanup = () => {};
afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

function setup() {
  const host = document.createElement("div");
  const root = document.createElement("div");
  const opener = document.createElement("button");
  opener.textContent = "重命名";
  document.body.append(host, root, opener);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS.map((definition) =>
      definition.name === "core/image"
        ? { ...definition, supports: { ...definition.supports, renaming: false } }
        : definition,
    ),
    tree: {
      v: 1,
      blocks: [
        {
          id: "group",
          type: "core/group",
          name: "章节 <一>",
          attrs: { templateLock: "all" },
          children: [{ id: "a", type: "core/paragraph", name: "开场", attrs: { text: "正文" } }],
        },
        { id: "b", type: "core/heading", attrs: { text: "第二节", level: 3 } },
        { id: "disabled", type: "core/image", name: "图片名称" },
        { id: "unknown", type: "missing/card", name: "保留 <未知>" },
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
  // 此场景只挂载区块卡、面包屑和弹窗，提供它们使用的外壳服务。
  const app = {
    store,
    announce,
    data: { type: { label: "文章" } } as AppServices["data"],
  } as unknown as AppServices;
  const onClose = vi.fn(() => renderApp(null));
  const renderApp = (id: string | null) => {
    render(
      <AppContext.Provider value={app}>
        <BlockPanel store={store} announce={announce} variant="sidebar" />
        <Breadcrumb />
        {id !== null && <BlockRenameDialog store={store} blockId={id} onClose={onClose} />}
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
  const select = (id: string) => {
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, find(id).pos)));
  };
  const open = async (id = "a") => {
    opener.focus();
    await act(() => renderApp(id));
  };
  cleanup = () => {
    render(null, root);
    canvas.destroy();
    host.remove();
    root.remove();
    opener.remove();
  };
  return { canvas, root, opener, announce, onClose, find, select, open };
}

const dialog = () => document.querySelector<HTMLElement>('.npe-block-rename[role="dialog"]');
const input = () => dialog()!.querySelector<HTMLInputElement>("input")!;
const button = (label: string) =>
  [...dialog()!.querySelectorAll<HTMLButtonElement>("button")].find(
    (element) => element.textContent === label,
  )!;
const click = (element: HTMLElement) => act(() => element.click());
async function typeName(value: string) {
  await act(() => {
    input().value = value;
    input().dispatchEvent(new Event("input", { bubbles: true }));
  });
}

it("同一篇文章完成重命名、取消、清空和独立撤销，并处理锁定、转义、能力禁用及目标失效", async () => {
  const { canvas, root, opener, announce, onClose, find, select, open } = setup();
  const { view, codec, schema } = canvas;
  select("a");
  await open();
  const before = view.state.doc;
  const description = root.querySelector(".npe-block-card__description")!.textContent;
  expect(dialog()!.getAttribute("aria-label")).toBe("重命名");
  expect(input().labels?.[0]?.textContent).toBe("显示名称");
  expect(input().placeholder).toBe("段落");
  expect(input().maxLength).toBe(-1);
  expect(document.activeElement).toBe(input());
  expect([input().selectionStart, input().selectionEnd]).toEqual([0, 2]);
  expect(button("保存").disabled).toBe(true);
  await click(button("保存"));
  expect(onClose).not.toHaveBeenCalled();
  await typeName("放弃修改");
  expect(button("保存").disabled).toBe(false);
  await typeName("开场");
  expect(button("保存").disabled).toBe(true);
  await typeName("放弃修改");
  await click(button("取消"));
  expect(view.state.doc).toBe(before);
  expect(announce).not.toHaveBeenCalled();
  expect(document.activeElement).toBe(opener);

  await open();
  const customName = '  引言 <img src=x onerror="alert(1)"> & "名称"  ';
  await typeName(customName);
  // 输入法候选确认不能触发表单保存。
  await act(() => {
    input().dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
    dialog()!
      .querySelector("form")!
      .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
  });
  expect(dialog()).not.toBeNull();
  expect(blockName(find("a").node)).toBe("开场");
  await act(() => {
    input().dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
  });

  // 弹窗打开期间位置和选区改变，保存仍追踪原来的稳定 ID。
  await act(() => {
    view.dispatch(view.state.tr.insert(0, schema.nodes.core_paragraph!.create({ id: "prefix" })));
    view.dispatch(view.state.tr.insertText("前", find("a").pos + 1));
    select("b");
  });
  expect(lockAt(view.state.doc, find("a").pos)).toEqual({ move: true, remove: true });
  await click(button("保存"));
  expect(dialog()).toBeNull();
  expect(document.activeElement).toBe(opener);
  expect(blockName(find("a").node)).toBe(customName);
  expect(blockName(find("b").node)).toBe("");
  expect(announce).toHaveBeenLastCalledWith(`区块名称修改为：「${customName}」。`);
  expect(rowLabel(codec, find("a").node)).toMatchObject({ label: customName, title: "段落" });
  expect(rowLabel(codec, find("b").node)).toMatchObject({ label: "第二节", title: "三级标题" });
  await act(() => select("a"));
  expect(root.querySelector(".npe-block-card__name")!.textContent).toBe(customName);
  expect(root.querySelector(".npe-block-card__badge-text")!.textContent).toBe("段落");
  expect(root.querySelector(".npe-block-card__description")!.textContent).toBe(description);
  expect(
    [...root.querySelectorAll(".npe-breadcrumb__item")].map((item) => item.textContent),
  ).toEqual(["文章", "章节 <一>", customName]);
  expect(root.querySelector("img[onerror]")).toBeNull();

  await act(() => {
    view.dispatch(view.state.tr.insertText("后", find("a").pos + 1));
    expect(undo(view.state, view.dispatch)).toBe(true);
  });
  expect(find("a").node.textContent).toBe("前正文");
  expect(blockName(find("a").node)).toBe(customName);
  await act(() => {
    expect(undo(view.state, view.dispatch)).toBe(true);
  });
  expect(blockName(find("a").node)).toBe("开场");
  expect(find("a").node.textContent).toBe("前正文");
  await act(() => {
    expect(redo(view.state, view.dispatch)).toBe(true);
  });

  await act(() => select("a"));
  await open();
  expect(input().value).toBe(customName);
  expect([input().selectionStart, input().selectionEnd]).toEqual([0, customName.length]);
  await typeName("");
  expect(button("保存").disabled).toBe(false);
  await click(button("保存"));
  expect(find("a").node.attrs[NAME_ATTR]).toBeNull();
  expect(announce).toHaveBeenLastCalledWith("区块名称重置为：「」。");
  await act(() => select("a"));
  expect(root.querySelector(".npe-block-card__name")!.textContent).toBe("段落");
  expect(root.querySelector(".npe-block-card__badge")).toBeNull();
  expect(root.querySelector('.npe-breadcrumb__item[aria-current="true"]')!.textContent).toBe(
    "段落",
  );
  expect(rowLabel(codec, find("a").node).label).toBe("段落");
  expect(document.activeElement).toBe(opener);
  await open();
  expect(button("保存").disabled).toBe(true);
  await click(button("取消"));
  await act(() => {
    expect(undo(view.state, view.dispatch)).toBe(true);
  });
  expect(blockName(find("a").node)).toBe(customName);

  const savedCount = announce.mock.calls.length;
  const closeCount = onClose.mock.calls.length;
  await open("missing");
  await open("disabled");
  await act(() => select("unknown"));
  await open("unknown");
  expect(onClose).toHaveBeenCalledTimes(closeCount + 3);
  expect(dialog()).toBeNull();
  expect(document.activeElement).toBe(opener);
  expect(rowLabel(codec, find("unknown").node)).toMatchObject({
    label: "保留 <未知>",
    title: "card",
  });
  expect(root.querySelector(".npe-block-card__name")!.textContent).toBe("保留 <未知>");
  expect(root.querySelector(".npe-block-card__badge-text")!.textContent).toBe("card");
  expect(root.querySelector('.npe-breadcrumb__item[aria-current="true"]')!.textContent).toBe(
    "保留 <未知>",
  );

  await open("b");
  await typeName("尚未保存");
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
  expect(blockName(find("b").node)).toBe("");
  expect(document.activeElement).toBe(opener);

  await open("prefix");
  await typeName("即将删除");
  await act(() => {
    const { pos, node } = find("prefix");
    view.dispatch(view.state.tr.delete(pos, pos + node.nodeSize));
  });
  expect(dialog()).toBeNull();
  expect(onClose).toHaveBeenCalledTimes(closeCount + 5);
  expect(document.activeElement).toBe(opener);
  expect(announce).toHaveBeenCalledTimes(savedCount);
});
