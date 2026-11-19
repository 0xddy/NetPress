import { EditorState, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { applyClassicLink, classicLinkValue, setLink } from "./commands";
import { parseHtml, serializeHtml } from "./html";
import { schema } from "./schema";

describe("经典编辑器的链接命令", () => {
  it("光标落在粗体片段内时读取整条链接，改地址保留文字格式，改名和移除不动两侧正文", () => {
    const doc = parseHtml('前<a href="/旧" target="_blank" title="提示">甲<strong>乙</strong>丙</a>后');
    let state = EditorState.create({ schema, doc, selection: TextSelection.create(doc, 3) });
    const dispatch = (tr: typeof state.tr) => { state = state.apply(tr); };
    expect(classicLinkValue(state)).toEqual({ href: "/旧", text: "甲乙丙", newTab: true });
    applyClassicLink("/新", false, "甲乙丙")(state, dispatch);
    expect(serializeHtml(state.doc)).toBe('前<a href="/新" title="提示">甲<strong>乙</strong>丙</a>后');
    applyClassicLink("/新", false, "丁")(state, dispatch);
    expect(serializeHtml(state.doc)).toBe('前<a href="/新" title="提示">丁</a>后');
    setLink("", false)(state, dispatch);
    expect(serializeHtml(state.doc)).toBe("前丁后");
  });

  it("空选区插入链接，跨段选区只改链接而保留段落及图片", () => {
    const doc = parseHtml('甲乙\n\n丙<img src="/图" alt="图">丁');
    let state = EditorState.create({ schema, doc, selection: TextSelection.create(doc, 2, doc.content.size - 2) });
    const dispatch = (tr: typeof state.tr) => { state = state.apply(tr); };
    expect(classicLinkValue(state).text).toBe("乙\n丙");
    applyClassicLink("/文章", false, "新文字")(state, dispatch);
    expect(serializeHtml(state.doc)).toBe('甲<a href="/文章">乙</a>\n\n<a href="/文章">丙<img src="/图" alt="图"></a>丁');
    state = state.apply(state.tr.setSelection(TextSelection.atEnd(state.doc)));
    applyClassicLink("/新", true)(state, dispatch);
    expect(serializeHtml(state.doc)).toContain('丁<a href="/新" target="_blank" rel="noopener">/新</a>');
    state = state.apply(state.tr.setSelection(TextSelection.atStart(state.doc)));
    applyClassicLink("/名", false, "标签")(state, dispatch);
    expect(serializeHtml(state.doc)).toContain('<a href="/名">标签</a>甲');
  });
});
