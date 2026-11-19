import { __, sprintf, type BlockTree } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, undo, undoDepth } from "prosemirror-history";
import { DOMParser, DOMSerializer } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { expect, it } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR, nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import { docToTree, treeToDoc } from "../serialize/json";
import { BlockTools } from "../toolbar/BlockTools";
import { QuoteFormatToolbar } from "../toolbar/QuoteFormatToolbar";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";
import { quoteInlineView } from "./quote-inline";
import { blockTarget, transformBlock, transformOptions } from "./blocks";
import { SiblingSelection } from "./block-selection";

it("引文完整画布场景：双编辑区、富文本换行、稳定DOM、绑定、出处显隐与独立撤销", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const ui = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        { id: "before", type: "core/paragraph", attrs: { text: "前文" } },
        { id: "pull", type: "core/pullquote" },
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
  const found = (id = "pull") => findById(view.state.doc, id)!;
  const figure = () => view.nodeDOM(found().pos) as HTMLElement;
  const select = (id = "pull") =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
  const patch = (key: string, value: unknown) =>
    view.dispatch(
      view.state.tr.setNodeAttribute(found().pos, key, value).setMeta("addToHistory", false),
    );
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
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
  try {
    act(() =>
      render(
        <>
          <BlockTools store={store} container={mount} announce={() => {}} />
          <QuoteFormatToolbar store={store} enabled announce={() => {}} />
        </>,
        ui,
      ),
    );
    act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar));
    await flush();
    const original = figure();
    const paragraph = original.querySelector<HTMLElement>(":scope > blockquote > p")!;
    const cite = original.querySelector<HTMLElement>(
      ":scope > blockquote > [data-quote-citation] > cite",
    )!;
    const inner = quoteInlineView(cite)!;
    expect(paragraph.getAttribute("data-placeholder")).toBe(__("Pullquote.QuotePlaceholder"));
    expect(cite.getAttribute("data-placeholder")).toBe(__("Pullquote.CitationPlaceholder"));
    expect(cite.hidden).toBe(true);
    select();
    await flush();
    expect(cite.hidden).toBe(false);
    expect(sidebar.querySelector('[data-attribute="value"]')).toBeNull();
    expect(sidebar.querySelector('[data-attribute="citation"]')).toBeNull();
    const labels = [...ui.querySelectorAll("button")].map((button) =>
      button.getAttribute("aria-label"),
    );
    expect(labels).toContain(__("Announce.Alignment"));
    expect(labels).toContain(__("BlockTools.AlignText"));
    expect(labels).not.toContain(__("Quote.AddCitation"));
    expect(labels).not.toContain(__("Quote.RemoveCitation"));
    await press(ui, __("BlockTools.AlignText"));
    await press(document.querySelector('[role="menu"]')!, __("BlockTools.AlignTextRight"));
    expect(found().node.attrs.textAlign).toBe("right");
    expect(figure()).toBe(original);
    expect(figure().querySelector("p")).toBe(paragraph);
    expect(figure().querySelector("cite")).toBe(cite);

    // 正文的 PM 直接持有行内内容；不存在内部段落区块。
    view.dispatch(
      view.state.tr.setSelection(TextSelection.create(view.state.doc, found().pos + 1)),
    );
    view.dispatch(view.state.tr.insertText("引文正文"));
    view.dispatch(
      view.state.tr.addMark(
        found().pos + 1,
        found().pos + 3,
        view.state.schema.marks.strong!.create(),
      ),
    );
    view.dispatch(
      view.state.tr.insert(found().pos + 3, view.state.schema.nodes.hard_break!.create()),
    );
    expect(paragraph.querySelector("strong")?.textContent).toBe("引文");
    expect(paragraph.querySelector("br")).not.toBeNull();
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, found().pos + 1, found().pos + 3),
      ),
    );
    view.focus();
    expect(document.getSelection()!.toString()).toBe("引文");

    cite.focus();
    inner.dispatch(inner.state.tr.insertText("示例作者"));
    inner.dispatch(inner.state.tr.setSelection(TextSelection.create(inner.state.doc, 0, 2)));
    await flush();
    expect(document.getSelection()!.toString()).toBe("示例");
    await press(document.querySelector(".npe-quote-format")!, __("Main.Italic"));
    expect(cite.querySelector("em")?.textContent).toBe("示例");
    expect(paragraph.querySelector("em")).toBeNull();
    expect(inner.state.selection.from).toBe(0);
    expect(inner.state.selection.to).toBe(2);
    expect(document.getSelection()!.toString()).toBe("示例");
    const enter = (shiftKey = false) =>
      cite.dispatchEvent(
        new KeyboardEvent("keydown", {
          key: "Enter",
          shiftKey,
          bubbles: true,
          cancelable: true,
        }),
      );
    inner.dispatch(inner.state.tr.setSelection(TextSelection.create(inner.state.doc, 2)));
    enter();
    expect(canvas.getTree().blocks[1]!.attrs!.citation).toBe("<em>示例<br></em>作者");
    inner.dispatch(inner.state.tr.setSelection(TextSelection.atEnd(inner.state.doc)));
    enter(true);
    expect(canvas.getTree().blocks[1]!.attrs!.citation).toBe("<em>示例<br></em>作者<br>");
    const beforeSplit = canvas.getTree();
    const depth = undoDepth(view.state);
    inner.dispatch(inner.state.tr.setSelection(TextSelection.atEnd(inner.state.doc)));
    enter();
    expect(canvas.getTree().blocks).toHaveLength(4);
    expect(canvas.getTree().blocks[2]!.type).toBe("core/paragraph");
    expect(view.state.selection).toBeInstanceOf(TextSelection);
    expect(undoDepth(view.state)).toBe(depth + 1);
    undo(view.state, view.dispatch);
    expect(canvas.getTree()).toEqual(beforeSplit);

    // 属性变化只重绘外壳，保持两个 editing host 及出处的选区。
    select();
    cite.focus();
    inner.dispatch(inner.state.tr.setSelection(TextSelection.create(inner.state.doc, 0, 2)));
    patch("textColor", "#cc2200");
    expect(figure()).toBe(original);
    expect(figure().querySelector("p")).toBe(paragraph);
    expect(figure().querySelector("cite")).toBe(cite);
    expect(inner.state.selection.toJSON()).toMatchObject({ anchor: 0, head: 2 });
    const citation = found().node.attrs.citation;
    patch(BINDINGS_ATTR, { citation: { source: "test", args: {} } });
    expect(cite.getAttribute("contenteditable")).toBe("false");
    inner.dispatch(inner.state.tr.insertText("绑定拒写"));
    enter();
    expect(found().node.attrs.citation).toBe(citation);
    expect(canvas.getTree().blocks).toHaveLength(3);
    patch(BINDINGS_ATTR, { value: { source: "test", args: {} } });
    const value = found().node.content;
    view.dispatch(view.state.tr.insertText("绑定正文拒写", found().pos + 1));
    expect(found().node.content.eq(value)).toBe(true);
    patch(BINDINGS_ATTR, null);
    view.setProps({ editable: () => false });
    view.dom.dispatchEvent(new Event("npe:layout"));
    expect(view.dom.getAttribute("contenteditable")).toBe("false");
    expect(cite.getAttribute("aria-readonly")).toBe("true");
    inner.dispatch(inner.state.tr.insertText("只读拒写"));
    enter();
    expect(found().node.attrs.citation).toBe(citation);
    expect(canvas.getTree().blocks).toHaveLength(3);
    view.setProps({ editable: () => true });
    view.dom.dispatchEvent(new Event("npe:layout"));

    select("after");
    expect(cite.hidden).toBe(false);
    select();
    view.dispatch(closeHistory(view.state.tr));
    inner.dispatch(inner.state.tr.delete(0, inner.state.doc.content.size));
    expect(cite.hidden).toBe(false);
    select("after");
    view.focus();
    expect(cite.hidden).toBe(true);
    select();
    expect(cite.hidden).toBe(false);
    inner.dispatch(inner.state.tr.insertText("恢复出处"));

    const tree = canvas.getTree();
    expect(docToTree(canvas.codec, treeToDoc(canvas.codec, tree))).toEqual(tree);
    const block = tree.blocks[1]!;
    expect(block.children).toBeUndefined();
    expect(block.attrs).not.toHaveProperty("citationFormat");
    expect(block.attrs!.value).toBe("<strong>引文</strong><br>正文");
    const exported = document.createElement("div");
    exported.append(
      DOMSerializer.fromSchema(canvas.schema).serializeFragment(view.state.doc.content),
    );
    const exportedFigure = exported.querySelector("figure")!;
    expect(exportedFigure.querySelectorAll("blockquote > p")).toHaveLength(1);
    expect(exportedFigure.querySelector("cite")?.innerHTML).toBe(block.attrs!.citation);
    const parsed = DOMParser.fromSchema(canvas.schema).parse(exported);
    const restored = docToTree(canvas.codec, parsed).blocks.find(
      (item) => item.type === "core/pullquote",
    )!;
    expect(restored.attrs!.value).toBe(block.attrs!.value);
    expect(restored.attrs!.citation).toBe(block.attrs!.citation);
    expect(restored.children).toBeUndefined();
    expect(found().node.type.name).toBe(nodeName("core/pullquote"));

    // 同一画布接着执行原生引文转换，所有转换均可一次撤销回完整树。
    const load = async (blocks: BlockTree["blocks"]) => {
      canvas.setTree({ v: 1, blocks });
      store.notify();
      select();
      await flush();
    };
    const convert = (to: string) =>
      transformBlock(canvas.codec, to)(view.state, view.dispatch, view);
    const menu = () => document.querySelector<HTMLElement>('[role="menu"]')!;
    const title = (name: string) =>
      CORE_BLOCKS.find((definition) => definition.name === name)!.title;
    const switchType = async (from: string, to: string) => {
      const source = from === "core/heading" ? __("Editor.HeadingLevel2") : title(from);
      await press(ui, sprintf(__("BlockTools.ChangeBlockTypeOrStyle"), source));
      await press(menu(), title(to));
    };
    const richValue = "<strong>转换正文</strong><br>下一行";
    const richCitation = '<em>转换作者</em><br><a href="https://example.test/source">来源</a>';
    for (const target of ["core/paragraph", "core/heading"]) {
      for (const value of [richValue, ""]) {
        await load([
          { id: "pull", type: "core/pullquote", attrs: { value, citation: richCitation } },
        ]);
        const before = canvas.getTree();
        if (target === "core/paragraph" && value) await switchType("core/pullquote", target);
        else expect(convert(target)).toBe(true);
        const converted = canvas.getTree().blocks;
        expect(converted.map((item) => item.type)).toEqual(value ? [target, target] : [target]);
        expect(converted.map((item) => item.attrs!.text)).toEqual(
          value ? [value, richCitation] : [richCitation],
        );
        expect(converted.every((item) => item.children === undefined)).toBe(true);
        undo(view.state, view.dispatch);
        expect(canvas.getTree()).toEqual(before);
      }
      await load([{ id: "pull", type: "core/pullquote" }]);
      expect(convert(target)).toBe(true);
      expect(canvas.getTree().blocks).toHaveLength(1);
      expect(canvas.getTree().blocks[0]!.type).toBe(target);
      expect(view.state.doc.firstChild!.content.size).toBe(0);
    }
    for (const source of ["core/paragraph", "core/heading"]) {
      await load([
        { id: "pull", type: source, attrs: { text: richValue, anchor: "retained-anchor" } },
      ]);
      const before = canvas.getTree();
      await switchType(source, "core/pullquote");
      expect(canvas.getTree().blocks[0]).toMatchObject({
        type: "core/pullquote",
        attrs: { value: richValue, anchor: "retained-anchor" },
      });
      undo(view.state, view.dispatch);
      expect(canvas.getTree()).toEqual(before);
    }
    const sharedQuoteAttrs = {
      citation: richCitation,
      anchor: "retained-anchor",
      textAlign: "right",
      textColor: "#cc2200",
    };
    await load([
      { id: "pull", type: "core/pullquote", attrs: { ...sharedQuoteAttrs, value: richValue } },
    ]);
    const pullquote = canvas.getTree();
    await switchType("core/pullquote", "core/quote");
    const quote = canvas.getTree();
    expect(quote.blocks).toMatchObject([
      {
        id: "pull",
        type: "core/quote",
        attrs: { ...sharedQuoteAttrs, citationFormat: "html" },
        children: [{ type: "core/paragraph", attrs: { text: richValue } }],
      },
    ]);
    await switchType("core/quote", "core/pullquote");
    expect(canvas.getTree()).toEqual(pullquote);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(quote);
    expect(convert("core/paragraph")).toBe(true);
    expect(canvas.getTree().blocks).toMatchObject([
      { id: "pull", type: "core/paragraph", attrs: { text: richValue } },
      { type: "core/paragraph", attrs: { text: richCitation } },
    ]);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(quote);

    const structuredSources: BlockTree["blocks"] = [
      { id: "pull", type: "core/heading", attrs: { level: 3, text: richValue } },
      {
        id: "pull",
        type: "core/list",
        children: [{ id: "item", type: "core/list-item", attrs: { text: "<em>列表项</em>" } }],
      },
    ];
    for (const source of structuredSources) {
      await load([source]);
      const before = canvas.getTree();
      expect(convert("core/quote")).toBe(true);
      const wrapped = canvas.getTree();
      expect(wrapped.blocks).toMatchObject([{ type: "core/quote", children: before.blocks }]);
      expect(convert("core/pullquote")).toBe(false);
      expect(canvas.getTree()).toEqual(wrapped);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(before);
    }

    for (const source of ["core/list", "core/code"]) {
      await load([{ id: "pull", type: source }]);
      expect(convert("core/pullquote")).toBe(false);
      expect(
        transformOptions(canvas.codec, blockTarget(view.state)!).map((option) => option.name),
      ).not.toContain("core/pullquote");
      await load([{ id: "pull", type: "core/pullquote", attrs: { value: richValue } }]);
      expect(convert(source)).toBe(false);
      expect(
        transformOptions(canvas.codec, blockTarget(view.state)!).map((option) => option.name),
      ).not.toContain(source);
    }

    await load([
      { id: "pull", type: "core/paragraph", attrs: { text: "<strong>第一段</strong>" } },
      { id: "second", type: "core/paragraph", attrs: { text: "<em>第二段</em>" } },
      { id: "neighbor", type: "core/paragraph", attrs: { text: "稳定邻块" } },
    ]);
    const selectMany = () =>
      view.dispatch(
        view.state.tr.setSelection(
          SiblingSelection.betweenBlocks(view.state.doc, found().pos, found("second").pos),
        ),
      );
    selectMany();
    await flush();
    const multiple = canvas.getTree();
    const neighbor = view.nodeDOM(found("neighbor").pos);
    await press(ui, __("BlockToolbar.TransformTo"));
    await press(menu(), __("Pullquote.Title"));
    expect(canvas.getTree().blocks[0]).toMatchObject({
      id: "pull",
      type: "core/pullquote",
      attrs: { value: "<strong>第一段</strong><br><em>第二段</em>" },
    });
    expect(canvas.getTree().blocks).toHaveLength(2);
    expect(view.nodeDOM(found("neighbor").pos)).toBe(neighbor);
    undo(view.state, view.dispatch);
    expect(canvas.getTree()).toEqual(multiple);
    patch("lock", { remove: true });
    selectMany();
    const locked = canvas.getTree();
    expect(convert("core/pullquote")).toBe(false);
    expect(canvas.getTree()).toEqual(locked);
    patch("lock", null);
    patch(BINDINGS_ATTR, { text: { source: "test", args: {} } });
    selectMany();
    const bound = canvas.getTree();
    expect(convert("core/pullquote")).toBe(false);
    expect(canvas.getTree()).toEqual(bound);
    const noteIds = ["11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222"];
    const noteRef = (id: string) => `<sup data-fn="${id}" class="fn"><a href="#${id}" id="${id}-link">9</a></sup>`;
    await load([
      { id: "pull", type: "core/pullquote", attrs: { value: `正文${noteRef(noteIds[0]!)}`, citation: `出处${noteRef(noteIds[1]!)}` } },
      { id: "notes", type: "core/footnotes", attrs: { notes: noteIds.map((id, index) => ({ id, content: `注释${index}` })) } },
    ]);
    expect(found().node.attrs.citation).toContain(">2</a>");
    expect(canvas.getTree().blocks.at(-1)!.attrs!.notes).toEqual(noteIds.map((id, index) => ({ id, content: `注释${index}` })));
  } finally {
    render(null, ui);
    render(null, sidebar);
    canvas.destroy();
    mount.remove();
    ui.remove();
    sidebar.remove();
  }
});
