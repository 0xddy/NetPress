import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { createCanvas, type Canvas } from "./create";
import { convertNavigationSubmenuToLink, isNavigationMode } from "./navigation";
import { undo, redo } from "prosemirror-history";
import { findById } from "../serialize/ids";
import { blockOf } from "../serialize/json";
import { removeBlocks } from "./blocks";
import { setNavigationLink } from "./navigation-menu";

const TREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/paragraph", attrs: { text: "二" } },
    {
      id: "g",
      type: "core/group",
      children: [{ id: "p", type: "core/paragraph", attrs: { text: "里面" } }],
    },
  ],
};

let hosts: HTMLElement[] = [];

function setup(): Canvas {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  return createCanvas(host, { definitions: CORE_BLOCKS, tree: TREE });
}

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
});

/** 往画布上按一个键。 */
function key(canvas: Canvas, init: KeyboardEventInit): void {
  canvas.view.dom.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, ...init }));
}

describe("导航模式", () => {
  it("更换导入的内容链接时更新目标，撤销恢复原目标和声明", () => {
    const canvas = setup();
    const { view } = canvas;
    const previous = {
      url: "/original", kind: "post-type", entityType: "page", targetId: 41,
      wpBindingDeclarations: {
        url: { source: "core/post-data", args: { field: "link" } },
        label: { source: "example/label" },
      },
    };
    canvas.setTree({ v: 1, blocks: [{
      id: "nav", type: "core/navigation", children: [{
        id: "link", type: "core/navigation-link", attrs: { label: "原页面", ...previous },
      }],
    }] });
    const attrs = () => blockOf(canvas.codec, findById(view.state.doc, "link")!.node).attrs;

    expect(setNavigationLink("link", "/original", true)(view.state, view.dispatch)).toBe(true);
    expect(attrs()).toMatchObject({ ...previous, opensInNewTab: true });
    expect(setNavigationLink("link", "https://example.com/", true)(view.state, view.dispatch)).toBe(true);
    expect(findById(view.state.doc, "link")!.node.attrs).toMatchObject({ kind: "custom", targetId: null, entityType: null });
    expect(attrs()?.wpBindingDeclarations).toEqual({ label: { source: "example/label" } });

    undo(view.state, view.dispatch);
    expect(attrs()).toMatchObject(previous);
    expect(setNavigationLink("link", "/new", true, { id: 82, type: "post", url: "/new", title: "新文章" })(view.state, view.dispatch)).toBe(true);
    expect(attrs()).toMatchObject({ url: "/new", kind: "post-type", targetId: 82, entityType: "post" });
  });

  it("Esc 整块选中并进导航模式，回车回到编辑", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    expect(isNavigationMode(view.state)).toBe(true);
    expect(view.state.selection instanceof NodeSelection).toBe(true);
    expect(view.state.selection.from).toBe(0);
    key(canvas, { key: "Enter" });
    expect(isNavigationMode(view.state)).toBe(false);
    expect(view.state.selection instanceof TextSelection).toBe(true);
  });

  it("↓ ↑ 在同级区块之间走，→ 进第一个子区块，← 回父级", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    key(canvas, { key: "ArrowDown" });
    expect(view.state.selection.from).toBe(view.state.doc.child(0).nodeSize);
    key(canvas, { key: "ArrowDown" });
    const groupPos = view.state.doc.content.size - view.state.doc.lastChild!.nodeSize;
    expect(view.state.selection.from).toBe(groupPos);
    key(canvas, { key: "ArrowRight" });
    expect(view.state.selection.from).toBe(groupPos + 1);
    key(canvas, { key: "ArrowLeft" });
    expect(view.state.selection.from).toBe(groupPos);
    key(canvas, { key: "ArrowUp" });
    expect(view.state.selection.from).toBe(view.state.doc.child(0).nodeSize);

    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "outer",
          type: "core/list",
          children: [
            {
              id: "parent",
              type: "core/list-item",
              attrs: { text: "父项" },
              children: [
                {
                  id: "inner",
                  type: "core/list",
                  children: [{ id: "child", type: "core/list-item", attrs: { text: "子项" } }],
                },
              ],
            },
          ],
        },
      ],
    });
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    // 左右键按实际列表层级导航，不选中列表项内部用来保存文字的首段。
    for (const [pressed, id] of [
      ["Escape", "parent"],
      ["ArrowRight", "inner"],
      ["ArrowRight", "child"],
      ["ArrowLeft", "inner"],
      ["ArrowLeft", "parent"],
      ["ArrowLeft", "outer"],
    ] as const) {
      key(canvas, { key: pressed });
      expect((view.state.selection as NodeSelection).node.attrs.id).toBe(id);
    }
  });

  it("导航模式里打字不会把整块替换掉", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    const before = view.state.doc.toString();
    const event = new KeyboardEvent("keydown", { key: "x", bubbles: true, cancelable: true });
    view.dom.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    expect(view.state.doc.toString()).toBe(before);
  });

  it("Backspace 删掉整块，还留在导航模式", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    key(canvas, { key: "Backspace" });
    expect(view.state.doc.childCount).toBe(2);

    // 导航结构删除与还原共用一次历史，显式转换不能丢弃真实子项。
    canvas.setTree({ v: 1, blocks: [{ id: "nav", type: "core/navigation", children: [{
      id: "sub", type: "core/navigation-submenu", name: "自定义名称",
      attrs: { label: "<strong>栏目</strong>", url: "/section", rel: "external", vendor: { keep: true } },
      bindings: { url: { source: "core/content", args: { key: "url" } } },
      children: [{ id: "child", type: "core/navigation-link", attrs: { label: "子项", url: "/child" } }],
    }] }] });
    const selectId = (id: string) => {
      const found = findById(view.state.doc, id)!;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found.pos)));
    };
    const convert = convertNavigationSubmenuToLink(canvas.codec);
    selectId("sub");
    const original = view.state.doc;
    expect(convert(view.state)).toBe(false);
    selectId("child");
    expect(removeBlocks(view.state, view.dispatch)).toBe(true);
    let converted = findById(view.state.doc, "sub")!.node;
    expect(converted.type.name).toBe("core_navigation_link");
    expect(blockOf(canvas.codec, converted)).toMatchObject({ id: "sub", name: "自定义名称",
      attrs: { label: "<strong>栏目</strong>", url: "/section", rel: "external", vendor: { keep: true } },
      bindings: { url: { source: "core/content" } } });
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(original)).toBe(true);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(findById(view.state.doc, "sub")!.node.type.name).toBe("core_navigation_link");
    canvas.setTree({ v: 1, blocks: [{ id: "nav", type: "core/navigation", children: [{
      id: "sub", type: "core/navigation-submenu", attrs: { label: "空栏目" },
      children: [{ id: "placeholder", type: "core/navigation-link" }],
    }] }] });
    selectId("sub");
    const placeholderTree = view.state.doc;
    expect(convert(view.state, view.dispatch, view)).toBe(true);
    converted = findById(view.state.doc, "sub")!.node;
    expect(converted.type.name).toBe("core_navigation_link");
    expect(converted.textContent).toBe("空栏目");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(placeholderTree)).toBe(true);
    view.setProps({ editable: () => false });
    expect(convert(view.state, view.dispatch, view)).toBe(false);
    view.setProps({ editable: () => true });
    const parent = findById(view.state.doc, "nav")!;
    view.dispatch(view.state.tr.setNodeMarkup(parent.pos, undefined, { ...parent.node.attrs, templateLock: "insert" }));
    expect(convert(view.state)).toBe(false);
  });

  it("共享菜单编辑保留原始子菜单 ID，同步删空仍保留子菜单", () => {
    const canvas = setup();
    const { view } = canvas;
    canvas.setTree({ v: 1, blocks: [{ id: "nav", type: "core/navigation", attrs: { ref: 7 }, children: [{
      id: "sub", type: "core/navigation-submenu", attrs: { label: "栏目", url: "/section" },
      children: [{ id: "child", type: "core/navigation-link", attrs: { label: "子项", url: "/child" } }],
    }] }] });
    const submenu = () => findById(view.state.doc, "sub")!;
    const child = findById(view.state.doc, "child")!;
    const convert = convertNavigationSubmenuToLink(canvas.codec);
    view.dispatch(view.state.tr
      .setNodeAttribute(0, "npSharedNavigationEditable", true)
      .setNodeAttribute(submenu().pos, "npMenuSourceId", "canonical-sub")
      .delete(child.pos, child.pos + child.node.nodeSize)
      .setMeta("navigationMenuSync", true).setMeta("addToHistory", false));
    expect(submenu().node.childCount).toBe(1);
    expect(submenu().node.type.name).toBe("core_navigation_submenu");

    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, submenu().pos)));
    const projection = view.state.apply(view.state.tr.setNodeAttribute(0, "npSharedNavigationEditable", false));
    expect(convert(projection)).toBe(false);
    expect(convert(view.state, view.dispatch, view)).toBe(true);
    expect(submenu().node.type.name).toBe("core_navigation_link");
    expect(submenu().node.attrs.npMenuSourceId).toBe("canonical-sub");
    expect(undo(view.state, view.dispatch)).toBe(true);

    view.dispatch(view.state.tr.insert(child.pos, child.node)
      .setMeta("navigationMenuSync", true).setMeta("addToHistory", false));
    const original = view.state.doc;
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, child.pos)));
    expect(removeBlocks(view.state, view.dispatch)).toBe(true);
    expect(submenu().node.type.name).toBe("core_navigation_link");
    expect(submenu().node.attrs.npMenuSourceId).toBe("canonical-sub");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(original)).toBe(true);
  });

  it("多选时 Esc 先清掉多选（同 WP 的「清除所选内容」）", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, 1, view.state.doc.child(0).nodeSize + 2),
      ),
    );
    key(canvas, { key: "Escape" });
    expect(isNavigationMode(view.state)).toBe(false);
    expect(view.state.selection.empty).toBe(true);
  });
});
