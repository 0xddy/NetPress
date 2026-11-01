import { EditorState, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ColorControl } from "./color-control";
import { setTextColor } from "./commands";
import { parseHtml, serializeHtml } from "./html";
import { schema } from "./schema";

afterEach(() => {
  vi.unstubAllGlobals();
  document.body.replaceChildren();
});

describe("经典编辑器的文字颜色", () => {
  it("主题色在 HTML 和可视化间往返，能改色、清除，也能给接下来输入的字着色", () => {
    const saved = '<span class="custom has-text-color has-old-color" lang="zh"><strong>原文</strong></span>结尾';
    const doc = parseHtml(saved);
    expect(serializeHtml(doc)).toBe(saved);
    let state = EditorState.create({ doc, schema, selection: TextSelection.create(doc, 1, 3) });
    function apply(slug: string | null) {
      return setTextColor(slug)(state, (tr) => { state = state.apply(tr); });
    }
    expect(apply("evil injected")).toBe(false);
    apply("primary");
    const changed = '<span class="custom has-primary-color" lang="zh"><strong>原文</strong></span>结尾';
    expect(serializeHtml(state.doc)).toBe(changed);
    expect(serializeHtml(parseHtml(changed))).toBe(changed);
    apply(null);
    expect(serializeHtml(state.doc)).toBe('<span class="custom" lang="zh"><strong>原文</strong></span>结尾');
    state = state.apply(state.tr.setSelection(TextSelection.atEnd(state.doc)));
    apply("text");
    state = state.apply(state.tr.insertText("新"));
    apply(null);
    state = state.apply(state.tr.insertText("字"));
    expect(serializeHtml(state.doc)).toContain('<span class="has-text-color">新</span>字');
  });

  it("用当前主题填充拆分按钮，重复着色、清除并在卸载时移除正文颜色规则", async () => {
    const colors = [
      { name: "主色", slug: "primary", value: "#1256ab" },
      { name: "文字", slug: "text", value: "#222222" },
    ];
    const fetch = vi.fn().mockResolvedValue(new Response(JSON.stringify({ colors })));
    vi.stubGlobal("fetch", fetch);
    vi.stubGlobal("CSS", { supports: () => true, escape: (slug: string) => slug });
    const onColor = vi.fn();
    const control = new ColorControl(onColor);
    document.body.append(control.element);
    const toggle = control.element.querySelector<HTMLButtonElement>(".npc-color-toggle")!;
    const apply = control.element.querySelector<HTMLButtonElement>(".npc-color-apply")!;
    try {
      await vi.waitFor(() => expect(toggle.disabled).toBe(false));
      expect(fetch.mock.calls[0]?.[0]).toBe("/api/v1/blocks/palette");
      expect([...document.styleSheets].some(sheet =>
        [...sheet.cssRules].some(rule => rule.cssText.includes(".npc-content .has-primary-color")))).toBe(true);
      toggle.click();
      expect(document.activeElement?.getAttribute("data-color")).toBe("text");
      document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
      (document.activeElement as HTMLButtonElement).click();
      apply.click();
      expect(onColor.mock.calls).toEqual([["primary"], ["primary"]]);
      toggle.click();
      document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      expect(document.activeElement).toBe(toggle);
      toggle.click();
      document.body.click();
      expect(toggle.getAttribute("aria-expanded")).toBe("false");
      toggle.click();
      control.element.querySelector<HTMLButtonElement>('[data-color=""]')!.click();
      expect(onColor).toHaveBeenLastCalledWith(null);
    } finally {
      control.destroy();
    }
    expect([...document.styleSheets].some(sheet =>
      [...sheet.cssRules].some(rule => rule.cssText.includes(".npc-content .has-primary-color")))).toBe(false);
  });
});
