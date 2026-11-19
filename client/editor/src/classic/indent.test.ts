import { EditorState, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { clearFormatting, indent, indentList, outdent, outdentList } from "./commands";
import { parseHtml, serializeHtml } from "./html";
import { classicIndentMax, schema } from "./schema";

describe("经典编辑器的缩进和清除格式", () => {
  it("缩进选中的段落和标题，保留对齐和行内格式，保存后仍能逐级减少", () => {
    const html = '<h2 class="has-text-align-right">甲<strong>乙</strong></h2>\n\n丙';
    const doc = parseHtml(html);
    let state = EditorState.create({ schema, doc, selection: TextSelection.create(doc, 1, doc.content.size - 1) });
    const dispatch = (tr: typeof state.tr) => { state = state.apply(tr); };
    expect(indentList(state)).toBe(false);
    expect(outdentList(state)).toBe(false);
    expect(outdent(state)).toBe(false);
    for (let i = 0; i < classicIndentMax; i++) expect(indent(state, dispatch)).toBe(true);
    expect(indent(state)).toBe(false);
    const saved = serializeHtml(state.doc);
    expect(saved).toBe('<h2 class="has-text-align-right has-classic-indent-8">甲<strong>乙</strong></h2>\n\n<p class="has-classic-indent-8">丙</p>');
    const restored = parseHtml(saved);
    state = EditorState.create({ schema, doc: restored, selection: TextSelection.create(restored, 1, restored.content.size - 1) });
    for (let i = 0; i < classicIndentMax; i++) expect(outdent(state, dispatch)).toBe(true);
    expect(serializeHtml(state.doc)).toBe(html);
    expect(serializeHtml(parseHtml('<p style="padding-left: 80px">旧</p>'))).toBe('<p class="has-classic-indent-2">旧</p>');
  });

  it("列表内的工具条缩进沿用列表层级", () => {
    const doc = parseHtml("<ul><li>甲</li><li>乙</li></ul>");
    let second = 0;
    doc.descendants((node, pos) => {
      if (node.text === "乙") second = pos;
    });
    let state = EditorState.create({ schema, doc, selection: TextSelection.create(doc, second) });
    const dispatch = (tr: typeof state.tr) => { state = state.apply(tr); };
    expect(indent(state, dispatch)).toBe(true);
    expect(state.doc.firstChild?.childCount).toBe(1);
    expect(serializeHtml(state.doc)).not.toContain("has-classic-indent");
    expect(outdent(state, dispatch)).toBe(true);
    expect(state.doc.eq(doc)).toBe(true);
  });

  it("清除选中文字的装饰保留链接和标题；在光标处清除只作用于随后输入的字", () => {
    const doc = parseHtml('<h2><a href="/文"><strong>甲乙</strong><code>丙</code></a></h2>');
    let state = EditorState.create({ schema, doc, selection: TextSelection.create(doc, 2) });
    const dispatch = (tr: typeof state.tr) => { state = state.apply(tr); };
    clearFormatting(state, dispatch);
    state = state.apply(state.tr.insertText("新"));
    expect(serializeHtml(state.doc)).toBe('<h2><a href="/文"><strong>甲</strong>新<strong>乙</strong><code>丙</code></a></h2>');
    state = state.apply(state.tr.setSelection(TextSelection.create(state.doc, 1, state.doc.content.size - 1)));
    clearFormatting(state, dispatch);
    expect(serializeHtml(state.doc)).toBe('<h2><a href="/文">甲新乙<code>丙</code></a></h2>');
  });
});
