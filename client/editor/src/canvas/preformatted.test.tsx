import { convertShortcodeGallery, galleryShortcode, shortcodeMedia } from "./shortcode";
import { nullMediaService } from "../media/service";
import { __, sprintf, type Block, type BlockTree } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { DOMParser, DOMSerializer } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { expect, it } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { cleanPastedHtml } from "../paste/html";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { findById } from "../serialize/ids";
import { docToTree, treeToDoc } from "../serialize/json";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";

it("预格式、诗歌与代码真实画布：保留空白、行内格式、合并历史和转换", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const ui = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const canvas = createCanvas(mount, { definitions: CORE_BLOCKS });
  const { view } = canvas;
  const store = createStore(canvas, null);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  };
  const found = (id = "a") => findById(view.state.doc, id)!;
  const caret = (offset = found().node.content.size, id = "a", end = offset) =>
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, found(id).pos + 1 + offset, found(id).pos + 1 + end),
      ),
    );
  const load = async (blocks: readonly Block[]) => {
    canvas.setTree({ v: 1, blocks } as BlockTree);
    caret();
    store.notify();
    await flush();
  };
  const patch = (key: string, value: unknown, id = "a") =>
    view.dispatch(
      view.state.tr.setNodeAttribute(found(id).pos, key, value).setMeta("addToHistory", false),
    );
  const key = (name: string, options: KeyboardEventInit = {}) => {
    const event = new KeyboardEvent("keydown", {
      key: name,
      bubbles: true,
      cancelable: true,
      ...options,
    });
    view.dom.dispatchEvent(event);
    return event;
  };
  const paste = (plain: string, html = "<h1>不应导入的格式</h1>") => {
    const event = new Event("paste", { bubbles: true, cancelable: true });
    Object.defineProperty(event, "clipboardData", {
      value: {
        getData: (type: string) => (type === "text/plain" ? plain : html),
        types: ["text/plain", "text/html"],
        files: [],
      },
    });
    view.dom.dispatchEvent(event);
  };
  const press = async (root: ParentNode, label: string) => {
    const button = [...root.querySelectorAll<HTMLButtonElement>("button")].find(
      (button) =>
        button.getAttribute("aria-label") === label || button.textContent?.trim() === label,
    );
    expect(button, label).toBeDefined();
    act(() => {
      button!.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
      button!.click();
    });
    await flush();
  };
  const title = (name: string) => CORE_BLOCKS.find((definition) => definition.name === name)!.title;
  const switchType = async (from: string, to: string) => {
    await press(ui, sprintf(__("BlockTools.ChangeBlockTypeOrStyle"), title(from)));
    await press(document.querySelector('[role="menu"]')!, title(to));
  };
  const rich =
    '  <strong>粗</strong> <em>斜</em> <code>码</code>\n\t<a href="https://example.test/poem">链接</a>  ';
  try {
    act(() => render(<BlockTools store={store} container={mount} announce={() => {}} />, ui));
    act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar));
    for (const type of ["core/preformatted", "core/verse"]) {
      await load([
        { id: "before", type: "core/paragraph", attrs: { text: "前文" } },
        { id: "a", type, attrs: { content: rich } },
        { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
      ]);
      const pre = view.nodeDOM(found().pos) as HTMLElement;
      expect(pre.tagName).toBe("PRE");
      expect(
        pre.classList.contains(type === "core/verse" ? "np-block-verse" : "np-block-preformatted"),
      ).toBe(true);
      expect(pre.textContent).toBe("  粗 斜 码\n\t链接  ");
      expect(pre.querySelector("strong")?.textContent).toBe("粗");
      expect(pre.querySelector("em")?.textContent).toBe("斜");
      expect(pre.querySelector("code")?.textContent).toBe("码");
      expect(pre.querySelector("a")?.getAttribute("href")).toBe("https://example.test/poem");
      expect(found().node.type.spec.code).not.toBe(true);
      expect(found().node.type.spec.whitespace).toBe("pre");
      const beforeTab = canvas.getTree();
      expect(key("Tab").defaultPrevented).toBe(false);
      expect(canvas.getTree()).toEqual(beforeTab);
      expect(sidebar.querySelector('[data-attribute="content"]')).toBeNull();
      expect(sidebar.textContent).not.toContain('"content":');

      caret(2, "a", 3);
      await flush();
      await press(ui, __("Main.Italic"));
      expect(found().node.rangeHasMark(2, 3, canvas.schema.marks.em!)).toBe(true);
      caret();
      const initial = canvas.getTree();
      key("Enter", { isComposing: true });
      key("Enter", { keyCode: 229 });
      expect(canvas.getTree()).toEqual(initial);
      view.setProps({ editable: () => false });
      key("Enter");
      paste("拒写");
      expect(canvas.getTree()).toEqual(initial);
      view.setProps({ editable: () => true });
      patch(BINDINGS_ATTR, { content: { source: "test", args: {} } });
      const bound = canvas.getTree();
      key("Enter");
      paste("拒写");
      expect(canvas.getTree()).toEqual(bound);
      patch(BINDINGS_ATTR, null);
      caret();
      view.dispatch(closeHistory(view.state.tr));
      view.dispatch(view.state.tr.setStoredMarks([canvas.schema.marks.strong!.create()]));
      key("Enter");
      expect(found().node.textContent.endsWith("\n")).toBe(true);
      expect(found().node.lastChild?.marks.some((mark) => mark.type.name === "strong")).toBe(true);
      key("Enter");
      const beforeExit = canvas.getTree();
      const history = undoDepth(view.state);
      key("Enter");
      expect(canvas.getTree().blocks).toHaveLength(4);
      expect(found().node.textContent.endsWith("\n")).toBe(false);
      expect(view.state.selection.$from.parent.type.name).toBe("core_paragraph");
      expect(undoDepth(view.state)).toBe(history + 1);
      undo(view.state, view.dispatch);
      expect(canvas.getTree()).toEqual(beforeExit);
      caret();
      key("Enter", { shiftKey: true });
      expect(found().node.textContent.endsWith("\n\n\n")).toBe(true);
      expect(canvas.getTree().blocks).toHaveLength(3);
      caret(0, "a", 2);
      paste("  \t<raw>\r\nnext  ");
      expect(found().node.textContent.startsWith("  \t<raw>\nnext  ")).toBe(true);
      expect(pre.querySelector("h1")).toBeNull();
      caret();
      paste('{"v":1,"blocks":[{"type":"core/heading"}]}');
      expect(found().node.textContent.endsWith('{"v":1,"blocks":[{"type":"core/heading"}]}')).toBe(
        true,
      );
      expect(canvas.getTree().blocks).toHaveLength(3);
      const tree = canvas.getTree();
      expect(docToTree(canvas.codec, treeToDoc(canvas.codec, tree))).toEqual(tree);
      const dom = document.createElement("div");
      dom.appendChild(
        DOMSerializer.fromSchema(canvas.schema).serializeFragment(view.state.doc.content),
      );
      const parsed = DOMParser.fromSchema(canvas.schema).parse(dom);
      expect(parsed.child(1).content.toJSON()).toEqual(found().node.content.toJSON());
      expect(tree.blocks[1]!.children).toBeUndefined();
      expect(tree.blocks[1]!.attrs).not.toHaveProperty("value");
      expect(tree.blocks[1]!.attrs).not.toHaveProperty("source");
      const leading = "\n  <code>整段内码</code>\n\t尾  ";
      await load([{ id: "a", type, attrs: { content: leading } }]);
      const copied = view.serializeForClipboard(view.state.doc.slice(0, found().node.nodeSize));
      const pasted = document.createElement("div");
      pasted.innerHTML = cleanPastedHtml(copied.dom.innerHTML);
      const fromHtml = docToTree(canvas.codec, DOMParser.fromSchema(canvas.schema).parse(pasted));
      expect(fromHtml.blocks[0]!.type).toBe(type);
      expect(fromHtml.blocks[0]!.attrs!.content).toBe(leading);
      await load([{ id: "a", type, attrs: { content: "<code>整段内码</code>" } }]);
      const onlyCode = view.serializeForClipboard(view.state.doc.slice(0, found().node.nodeSize));
      pasted.innerHTML = cleanPastedHtml(onlyCode.dom.innerHTML);
      const knownPre = docToTree(canvas.codec, DOMParser.fromSchema(canvas.schema).parse(pasted));
      expect(knownPre.blocks[0]!.type).toBe(type);
      expect(knownPre.blocks[0]!.attrs!.content).toBe("<code>整段内码</code>");

      // 同类的前后合并保留行内标记，双换行与删除属于一个撤销动作。
      for (const direction of ["Backspace", "Delete"]) {
        await load([
          { id: "a", type, attrs: { content: "<strong>左</strong>" } },
          { id: "b", type, attrs: { content: "<em>右</em>" } },
          { id: "after", type: "core/paragraph", attrs: { text: "邻块" } },
        ]);
        caret(direction === "Backspace" ? 0 : 1, direction === "Backspace" ? "b" : "a");
        const original = canvas.getTree();
        key(direction);
        expect(found().node.textContent).toBe("左\n\n右");
        expect(canvas.getTree().blocks).toHaveLength(2);
        expect((view.nodeDOM(found().pos) as HTMLElement).querySelector("em")?.textContent).toBe(
          "右",
        );
        undo(view.state, view.dispatch);
        expect(canvas.getTree()).toEqual(original);
        for (const id of ["a", "b"]) {
          patch("lock", { remove: true }, id);
          caret(direction === "Backspace" ? 0 : 1, direction === "Backspace" ? "b" : "a");
          const locked = canvas.getTree();
          key(direction);
          expect(canvas.getTree()).toEqual(locked);
          patch("lock", null, id);
          patch(BINDINGS_ATTR, { content: { source: "test", args: {} } }, id);
          const protectedTree = canvas.getTree();
          if (id !== (direction === "Backspace" ? "b" : "a")) {
            key(direction);
            expect(canvas.getTree()).toEqual(protectedTree);
          } else {
            expect(view.state.selection).toBeInstanceOf(NodeSelection);
          }
          patch(BINDINGS_ATTR, null, id);
        }
      }
      await load([
        {
          id: "a",
          type,
          attrs: {
            content: '<strong>左</strong><img src="https://example.test/inline.png" alt="图">',
          },
        },
        { id: "b", type, attrs: { content: "<em>右</em><br>尾" } },
      ]);
      const leftContent = found().node.content;
      const rightContent = found("b").node.content;
      caret();
      key("Delete");
      expect(
        found().node.content.eq(
          leftContent.addToEnd(canvas.schema.text("\n\n")).append(rightContent),
        ),
      ).toBe(true);
      expect(
        (view.nodeDOM(found().pos) as HTMLElement).querySelector("img")?.getAttribute("src"),
      ).toBe("https://example.test/inline.png");
      expect((view.nodeDOM(found().pos) as HTMLElement).querySelector("br")).not.toBeNull();
      await load([{ id: "a", type, attrs: { content: "尾<br><br>" } }]);
      key("Enter");
      expect(canvas.getTree().blocks).toHaveLength(2);
      expect(found().node.textContent).toBe("尾");
      await load([
        {
          id: "group",
          type: "core/group",
          attrs: { templateLock: "insert" },
          children: [{ id: "a", type, attrs: { content: "尾\n\n" } }],
        },
      ]);
      key("Enter");
      expect(found("group").node.childCount).toBe(1);
      expect(found().node.textContent).toBe("尾\n\n\n");
      await load([
        {
          id: "quote",
          type: "core/quote",
          attrs: { allowedBlocks: [type] },
          children: [{ id: "a", type, attrs: { content: "尾\n\n" } }],
        },
      ]);
      key("Enter");
      expect(found("quote").node.childCount).toBe(1);
      expect(found().node.textContent).toBe("尾\n\n\n");
      await load([{ id: "a", type }]);
      expect((view.nodeDOM(found().pos) as HTMLElement).getAttribute("data-placeholder")).toBe(
        __(type === "core/verse" ? "Preformatted.PoetryPlaceholder" : "Preformatted.Placeholder"),
      );
      if (type === "core/verse") {
        await press(ui, __("BlockTools.AlignText"));
        await press(document.querySelector('[role="menu"]')!, __("BlockTools.AlignTextRight"));
        expect(found().node.attrs.textAlign).toBe("right");
      }
    }

    // 转换必须经过真实类型菜单，锚点和既有格式随正文保留。
    const pairs = [
      ["core/paragraph", "core/verse"],
      ["core/verse", "core/paragraph"],
      ["core/paragraph", "core/preformatted"],
      ["core/code", "core/preformatted"],
      ["core/verse", "core/preformatted"],
      ["core/preformatted", "core/paragraph"],
      ["core/preformatted", "core/code"],
      ["core/preformatted", "core/verse"],
    ];
    for (const [source, target] of pairs) {
      const attrs =
        source === "core/paragraph"
          ? { text: "<strong>转换</strong><br>下一行" }
          : source === "core/code"
            ? { text: "转换\n下一行", formattedText: "<strong>转换</strong>\n下一行" }
            : { content: "<strong>转换</strong>\n下一行" };
      await load([{ id: "a", type: source!, attrs: { ...attrs, anchor: "poem" } }]);
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      await flush();
      const original = canvas.getTree();
      await switchType(source!, target!);
      expect(canvas.getTree().blocks[0]!.type).toBe(target);
      expect(
        found().node.textBetween(0, found().node.content.size, "", (leaf) =>
          leaf.type.name === "hard_break" ? "\n" : "",
        ),
      ).toBe("转换\n下一行");
      expect(found().node.attrs.anchor).toBe("poem");
      expect(
        found().node.rangeHasMark(0, 2, canvas.schema.marks.strong!),
        `${source}→${target}`,
      ).toBe(true);
      undo(view.state, view.dispatch);
      expect(canvas.getTree()).toEqual(original);
    }
    // 专用 pre 标记优先于通用预格式规则；其余文本模型仍保留各自身份。
    const plainPreText = ' \n\t[unknown q="x"]\n  ';
    for (const [type, attribute] of [
      ["core/preformatted", "content"], ["core/code", "text"], ["core/verse", "content"],
      ["core/markdown", "source"], ["core/shortcode", "text"],
    ] as const) {
      await load([{ id: "a", type, attrs: { [attribute]: plainPreText } }]);
      const host = document.createElement("div");
      host.append(DOMSerializer.fromSchema(canvas.schema).serializeFragment(view.state.doc.content));
      const parsed = DOMParser.fromSchema(canvas.schema).parse(host);
      expect(docToTree(canvas.codec, parsed).blocks[0], type).toMatchObject({ type, attrs: { [attribute]: plainPreText } });
    }
    for (const code of [false, true]) {
      const host = document.createElement("div");
      const pre = host.appendChild(document.createElement("pre"));
      const content = code ? pre.appendChild(document.createElement("code")) : pre;
      content.textContent = plainPreText;
      expect(docToTree(canvas.codec, DOMParser.fromSchema(canvas.schema).parse(host)).blocks[0]).toMatchObject({
        type: code ? "core/code" : "core/preformatted",
        attrs: { [code ? "text" : "content"]: plainPreText },
      });
    }
    // 简码与代码共用纯文本历史，但不进行隐式标签迁移。
    for (const text of ['  [unknown q="x"]\n内容[/unknown]  ', '[[gallery ids="1"]]', '[outer][gallery ids="1"][/outer]', '[gallery ids="1,2"]']) {
      await load([{ id: "a", type: "core/shortcode", attrs: { text } }]);
      expect(canvas.getTree().blocks[0]).toMatchObject({ type: "core/shortcode", attrs: { text } });
      expect((view.nodeDOM(found().pos) as HTMLElement).querySelector('[role="textbox"]')).not.toBeNull();
      const roundtrip = DOMParser.fromSchema(canvas.schema).parse((() => {
        const host = document.createElement("div");
        host.append(DOMSerializer.fromSchema(canvas.schema).serializeFragment(view.state.doc.content));
        return host;
      })());
      expect(docToTree(canvas.codec, roundtrip).blocks[0]).toMatchObject({ type: "core/shortcode", attrs: { text } });
      caret();
      key("Enter");
      expect(found().node.textContent).toBe(text + "\n");
      undo(view.state, view.dispatch);
      expect(found().node.textContent).toBe(text);
    }
    expect(galleryShortcode('[[gallery ids="1"]]')).toBeNull();
    expect(galleryShortcode('[gallery]')).toBeNull();
    expect(galleryShortcode('[gallery ids="1"]tail')).toBeNull();
    expect(galleryShortcode('[gallery ids="1" title="a]b"]')?.title).toBe("a]b");
    shortcodeMedia.set(canvas.codec, { ...nullMediaService, get: async id => ({ id, url: `https://example.test/${id}.jpg`, mimeType: "image/jpeg", title: "图片", alt: "替代文字", fileName: "a.jpg" }) });
    await load([{ id: "a", type: "core/shortcode", attrs: { text: '[gallery ids="1,2" columns="2" link="file"]', lock: { move: true }, metadata: { name: "图集源" } } }]);
    caret();
    const sourceShortcode = canvas.getTree();
    await switchType("core/shortcode", "core/gallery");
    expect(canvas.getTree().blocks[0]).toMatchObject({ id: "a", type: "core/gallery", attrs: { columns: 2, lock: { move: true } } });
    expect(canvas.getTree().blocks[0]!.children).toHaveLength(2);
    undo(view.state, view.dispatch);
    expect(canvas.getTree()).toEqual(sourceShortcode);
    redo(view.state, view.dispatch);
    expect(canvas.getTree().blocks[0]!.type).toBe("core/gallery");
    undo(view.state, view.dispatch);
    let releaseMedia: (() => void) | undefined;
    const waitingMedia = new Promise<void>(resolve => { releaseMedia = resolve; });
    shortcodeMedia.set(canvas.codec, { ...nullMediaService, get: async id => {
      await waitingMedia;
      return { id, url: `https://example.test/${id}.jpg`, mimeType: "image/jpeg", title: "图片", alt: "", fileName: "a.jpg" };
    } });
    expect(convertShortcodeGallery(canvas.codec)(view.state, view.dispatch, view)).toBe(true);
    // 请求期间修改文本后，迟到媒体结果不得把更新后的源码转换掉。
    caret();
    view.dispatch(view.state.tr.insertText(" 新正文"));
    const revisedShortcode = canvas.getTree();
    releaseMedia!();
    await flush();
    expect(canvas.getTree()).toEqual(revisedShortcode);
    shortcodeMedia.set(canvas.codec, nullMediaService);
    await load([{ id: "a", type: "core/shortcode", attrs: { text: '[gallery ids="1"]' } }]);
    caret();
    const missingMedia = canvas.getTree();
    expect(convertShortcodeGallery(canvas.codec)(view.state, view.dispatch, view)).toBe(true);
    await flush();
    expect(canvas.getTree()).toEqual(missingMedia);
    for (const attrs of [{ lock: { editing: true } }, { templateLock: "contentOnly" }]) {
      await load([{ id: "a", type: "core/shortcode", attrs: { text: '[gallery ids="1"]', ...attrs } }]);
      caret();
      expect(convertShortcodeGallery(canvas.codec)(view.state, undefined, view)).toBe(false);
      const original = canvas.getTree();
      key("Enter");
      expect(canvas.getTree()).toEqual(original);
    }
    await load([{ id: "a", type: "core/paragraph", attrs: { text: "邻段" } }]);
    key("Enter");
    expect(canvas.getTree().blocks.map((block) => block.type)).toEqual([
      "core/paragraph",
      "core/paragraph",
    ]);
    await load([
      { id: "a", type: "core/code", attrs: { text: "源码", formattedText: "<strong>源码</strong>" } },
      { id: "b", type: "core/code", attrs: { text: "邻块", formattedText: "<em>邻块</em>" } },
    ]);
    patch(BINDINGS_ATTR, { text: { source: "test", args: {} } });
    caret(0, "b");
    const boundCode = canvas.getTree();
    key("Backspace");
    expect(canvas.getTree()).toEqual(boundCode);
    patch(BINDINGS_ATTR, null);
    const codePair = canvas.getTree();
    key("Backspace");
    const mergedCode = canvas.getTree();
    expect(mergedCode.blocks).toHaveLength(1);
    expect(mergedCode.blocks[0]).toMatchObject({
      id: "a",
      type: "core/code",
      attrs: { text: "源码\n\n邻块", formattedText: "<strong>源码</strong>\n\n<em>邻块</em>" },
    });
    undo(view.state, view.dispatch);
    expect(canvas.getTree()).toEqual(codePair);

    caret();
    key("Enter", { shiftKey: true });
    expect(found().node.textContent).toBe("源码\n");
    expect(canvas.getTree().blocks).toHaveLength(2);
    key("Enter");
    const codeBeforeExit = canvas.getTree();
    expect(found().node.textContent).toBe("源码\n\n");
    key("Enter");
    expect(found().node.textContent).toBe("源码");
    expect(canvas.getTree().blocks.map((block) => block.type)).toEqual([
      "core/code",
      "core/paragraph",
      "core/code",
    ]);
    expect(view.state.selection.$from.parent.type.name).toBe("core_paragraph");
    undo(view.state, view.dispatch);
    expect(canvas.getTree()).toEqual(codeBeforeExit);

    caret();
    paste("\t<新>\r\n尾");
    const editedCode = canvas.getTree();
    expect(editedCode.blocks[0]!.attrs!.text).toBe("源码\n\n\t<新>\n尾");
    expect(editedCode.blocks[0]!.attrs!.formattedText).toContain("<strong>源码");
    expect(docToTree(canvas.codec, treeToDoc(canvas.codec, editedCode))).toEqual(editedCode);
  } finally {
    render(null, ui);
    render(null, sidebar);
    canvas.destroy();
    mount.remove();
    ui.remove();
    sidebar.remove();
  }
});
