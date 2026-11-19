import { __ } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { DOMParser, DOMSerializer, Fragment, Slice } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { expect, it } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { findById } from "../serialize/ids";
import { docToTree } from "../serialize/json";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";

it("阅读更多整场景：原生文字链接、换行与插段落、设置重置、格式边界及绑定只读", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const ui = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        { id: "before", type: "core/paragraph", attrs: { text: "前文" } },
        { id: "read", type: "core/read-more", attrs: { className: "retained" } },
        { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
      ],
    },
  });
  const view = canvas.view;
  const store = createStore(canvas, null);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "read") => findById(view.state.doc, id)!;
  const anchor = () => view.nodeDOM(found().pos) as HTMLElement;
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  };
  const cursor = (offset: number, to = offset) =>
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, found().pos + 1 + offset, found().pos + 1 + to),
      ),
    );
  const select = () =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found().pos)));
  const patch = (key: string, value: unknown) =>
    view.dispatch(
      view.state.tr.setNodeAttribute(found().pos, key, value).setMeta("addToHistory", false),
    );
  const key = (key: string, options: KeyboardEventInit = {}) =>
    view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true, ...options }),
    );
  const press = async (root: ParentNode, label: string) => {
    const button = [...root.querySelectorAll<HTMLButtonElement>("button")].find(
      (button) =>
        button.getAttribute("aria-label") === label ||
        button.textContent?.trim() === label ||
        button.querySelector(".npe-c-menu__text > span")?.textContent === label,
    );
    expect(button, label).toBeDefined();
    act(() => {
      button!.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
      button!.click();
    });
    await flush();
  };
  const toggle = () => sidebar.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
  try {
    act(() =>
      render(
        <BlockTools
          store={store}
          container={mount}
          announce={() => {}}
          onEditBlockHtml={() => {}}
        />,
        ui,
      ),
    );
    act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar));
    select();
    await flush();
    const original = anchor();
    const before = view.nodeDOM(found("before").pos);
    const after = view.nodeDOM(found("after").pos);
    expect(original.tagName).toBe("A");
    expect(original.hasAttribute("href")).toBe(false);
    expect(original.getAttribute("data-placeholder")).toBe(__("ContentBoundary.ReadMore"));
    expect(found().node.content.size).toBe(0);
    expect(sidebar.querySelector('[data-attribute="content"]')).toBeNull();
    expect(sidebar.querySelectorAll('[role="tab"]')).toHaveLength(2);
    expect(toggle().checked).toBe(false);
    await press(sidebar, __("Cover.Styles"));
    expect(sidebar.querySelector(".npe-content-boundary-settings")).toBeNull();
    await press(sidebar, __("Cover.Settings"));
    expect(toggle().checked).toBe(false);

    cursor(0);
    view.dispatch(view.state.tr.insertText("阅读中文全文"));
    cursor(0, 2);
    await flush();
    await press(ui, __("Main.Bold"));
    cursor(2, 4);
    await flush();
    await press(ui, __("Main.Italic"));
    expect(anchor().querySelector("strong")?.textContent).toBe("阅读");
    expect(anchor().querySelector("em")?.textContent).toBe("中文");
    expect(ui.querySelector(`button[aria-label="${__("Common.Link")}"]`)).toBeNull();
    // Ctrl K 由外壳发出请求；区块工具栏仍拒绝打开链接层。
    key("k", { ctrlKey: true });
    let linkRequestClosed = false;
    act(() =>
      render(
        <BlockTools
          store={store}
          container={mount}
          announce={() => {}}
          linkRequested
          onLinkClose={() => { linkRequestClosed = true; }}
          onEditBlockHtml={() => {}}
        />,
        ui,
      ),
    );
    await flush();
    expect(document.querySelector(".npe-link-popover")).toBeNull();
    expect(linkRequestClosed).toBe(true);
    await press(ui, __("Common.More"));
    expect(document.querySelector('[role="menu"]')!.textContent).not.toContain(
      __("Footnotes.Insert"),
    );
    await press(document.querySelector('[role="menu"]')!, __("BlockFormats.InlineCode"));
    expect(anchor().querySelector("code")?.textContent).toBe("中文");
    await press(ui, __("MoreMenu.Options"));
    expect(document.querySelector('[role="menu"]')!.textContent).not.toContain(
      __("BlockHtml.Edit"),
    );
    const optionsButton = [...ui.querySelectorAll<HTMLButtonElement>("button")].find(
      (button) => button.getAttribute("aria-label") === __("MoreMenu.Options"),
    )!;
    act(() => optionsButton.click());
    await flush();
    expect(anchor()).toBe(original);

    cursor(2);
    key("Enter");
    expect(anchor().querySelectorAll("br:not(.ProseMirror-trailingBreak)")).toHaveLength(1);
    cursor(3);
    key("Enter", { shiftKey: true });
    expect(anchor().querySelectorAll("br:not(.ProseMirror-trailingBreak)")).toHaveLength(2);
    cursor(found().node.content.size);
    const old = canvas.getTree();
    key("Enter", { isComposing: true });
    expect(canvas.getTree()).toEqual(old);
    const depth = undoDepth(view.state);
    key("Enter");
    expect(canvas.getTree().blocks[2]!.type).toBe("core/paragraph");
    expect(canvas.getTree().blocks).toHaveLength(4);
    expect(undoDepth(view.state)).toBe(depth + 1);
    undo(view.state, view.dispatch);
    expect(canvas.getTree()).toEqual(old);
    cursor(0);
    key("Backspace");
    expect(canvas.getTree()).toEqual(old);
    cursor(found().node.content.size);
    key("Delete");
    expect(canvas.getTree()).toEqual(old);
    expect(view.nodeDOM(found("before").pos)).toBe(before);
    expect(view.nodeDOM(found("after").pos)).toBe(after);

    select();
    await flush();
    view.dispatch(closeHistory(view.state.tr));
    const settingsTree = canvas.getTree();
    act(() => toggle().click());
    await flush();
    expect(found().node.attrs.linkTarget).toBe("_blank");
    expect(found().node.attrs.className).toBe("retained");
    undo(view.state, view.dispatch);
    await flush();
    expect(canvas.getTree()).toEqual(settingsTree);
    redo(view.state, view.dispatch);
    await flush();
    expect(toggle().checked).toBe(true);
    await press(sidebar, __("GallerySettings.Options"));
    await press(document.querySelector('[role="menu"]')!, __("ReadMore.OpenInNewTab"));
    expect(found().node.attrs.linkTarget).toBe("_self");
    undo(view.state, view.dispatch);
    await flush();
    expect(found().node.attrs.linkTarget).toBe("_blank");
    await press(sidebar, __("GallerySettings.Options"));
    await press(document.querySelector('[role="menu"]')!, __("GallerySettings.ResetAll"));
    expect(found().node.attrs.linkTarget).toBe("_self");
    undo(view.state, view.dispatch);
    await flush();
    expect(found().node.attrs.linkTarget).toBe("_blank");
    patch("linkTarget", "named-window");
    await flush();
    expect(toggle().checked).toBe(false);
    await press(sidebar, __("GallerySettings.Options"));
    const menu = document.querySelector('[role="menu"]')!;
    expect(menu.textContent).toContain(__("Common.Reset"));
    await press(menu, __("ReadMore.OpenInNewTab"));
    expect(found().node.attrs.linkTarget).toBe("_self");

    patch(BINDINGS_ATTR, { linkTarget: { source: "test", args: {} } });
    await flush();
    expect(toggle().disabled).toBe(true);
    act(() => toggle().click());
    expect(found().node.attrs.linkTarget).toBe("_self");
    patch(BINDINGS_ATTR, { content: { source: "test", args: {} } });
    const bound = canvas.getTree();
    cursor(0);
    view.dispatch(view.state.tr.insertText("拒绝", found().pos + 1));
    key("Enter");
    expect(canvas.getTree()).toEqual(bound);
    view.someProp("handlePaste", (handler) =>
      handler(
        view,
        new Event("paste") as ClipboardEvent,
        new Slice(Fragment.from(view.state.schema.text("拒绝粘贴")), 0, 0),
      ),
    );
    expect(canvas.getTree()).toEqual(bound);
    patch(BINDINGS_ATTR, null);
    view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(toggle().disabled).toBe(true);
    const readonly = canvas.getTree();
    cursor(0);
    key("Enter");
    act(() => toggle().click());
    expect(canvas.getTree()).toEqual(readonly);
    view.setProps({ editable: () => true });

    // 富粘贴不引入可交互的链接与脚注，普通强调格式保留。
    cursor(found().node.content.size);
    const paste = new Slice(
      Fragment.fromArray([
        view.state.schema.text("粘贴", [
          view.state.schema.marks.strong!.create(),
          view.state.schema.marks.link!.create({ href: "https://example.test" }),
        ]),
        view.state.schema.nodes.footnote!.create({ id: "11111111-1111-4111-8111-111111111111" }),
      ]),
      0,
      0,
    );
    view.someProp("handlePaste", (handler) =>
      handler(view, new Event("paste") as ClipboardEvent, paste),
    );
    expect(found().node.textContent).toContain("粘贴");
    expect(anchor().querySelector("a, sup[data-fn]")).toBeNull();
    expect(anchor().querySelectorAll("strong").length).toBeGreaterThan(0);
    const tree = canvas.getTree();
    const block = tree.blocks[1]!;
    expect(block.attrs!.content).toContain("<strong>阅读<br><br></strong>");
    expect(block.attrs).not.toHaveProperty("href");
    expect(block.attrs).not.toHaveProperty("postId");
    expect(block.children).toBeUndefined();
    expect(found().node.attrs).not.toHaveProperty("content");
    const exported = document.createElement("div");
    exported.append(
      DOMSerializer.fromSchema(canvas.schema).serializeFragment(view.state.doc.content),
    );
    expect(exported.querySelectorAll("a.np-block-read-more")).toHaveLength(1);
    const restored = docToTree(canvas.codec, DOMParser.fromSchema(canvas.schema).parse(exported));
    expect(restored.blocks[1]!.attrs!.content).toBe(block.attrs!.content);
    // 同一画布验证父容器允许列表与模板锁；末尾 Enter 不能绕过插块约束。
    for (const { type, attrs } of [
      { type: "core/media-text", attrs: { allowedBlocks: ["core/read-more"] } },
      { type: "core/group", attrs: { templateLock: "all" } },
    ]) {
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "group",
            type,
            attrs,
            children: [{ id: "read", type: "core/read-more", attrs: { content: "受限文字" } }],
          },
        ],
      });
      cursor(found().node.content.size);
      const locked = canvas.getTree();
      key("Enter");
      expect(canvas.getTree()).toEqual(locked);
      cursor(2);
      key("Enter", { shiftKey: true });
      expect(found().node.childCount).toBe(3);
    }
    // 整块选区删除仍使用既有区块通路，撤销恢复一次完整区块。
    canvas.setTree({
      v: 1,
      blocks: [
        { id: "read", type: "core/read-more", attrs: { content: "整块" } },
        { id: "tail", type: "core/paragraph", attrs: { text: "保留" } },
      ],
    });
    select();
    const deletion = canvas.getTree();
    key("Backspace");
    expect(findById(view.state.doc, "read")).toBeNull();
    undo(view.state, view.dispatch);
    expect(canvas.getTree()).toEqual(deletion);
  } finally {
    render(null, ui);
    render(null, sidebar);
    canvas.destroy();
    mount.remove();
    ui.remove();
    sidebar.remove();
  }
});
