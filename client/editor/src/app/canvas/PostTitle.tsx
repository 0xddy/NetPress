/**
 * 画布里的标题（照 WordPress 的 PostTitle）：一个可编辑的 h1，样式跟主题（在 .npe-canvas 作用域里，主题的 h1 规则管得到），
 * 空着时显示「添加标题」。只收纯文本：粘贴去格式、换行压成空格；回车跳到正文第一个区块（不是空段落就在最前面插一个）。
 * 聚焦时设置栏切回「文章」标签。
 */
import { __ } from "@netpress/editor-sdk";
import { TextSelection } from "prosemirror-state";
import { useLayoutEffect, useRef } from "preact/hooks";
import { isEmptyParagraph } from "../../canvas/blocks";
import { nodeName } from "../../schema/schema";
import { useApp, usePost } from "../services";

function clean(text: string): string {
  return text.replace(/[\r\n]+/g, " ");
}

/** 标题。 */
export function PostTitle() {
  const app = useApp();
  usePost(app.post);
  const title = app.post.current().title;
  const element = useRef<HTMLHeadingElement>(null);

  // 外面改了标题（代码编辑器、恢复修订）且不在编辑时，把 DOM 对齐
  useLayoutEffect(() => {
    const el = element.current;
    if (!el || document.activeElement === el) return;
    if (el.textContent !== title) el.textContent = title;
  }, [title]);

  const onInput = () => {
    const el = element.current;
    if (!el) return;
    const text = clean(el.textContent ?? "");
    app.post.edit({ title: text });
    app.autosave.current?.markChanged();
  };

  const toFirstBlock = () => {
    const { view, schema } = app.store.canvas;
    const first = view.state.doc.firstChild;
    let tr = view.state.tr;
    if (!first || !isEmptyParagraph(first)) {
      const paragraph = schema.nodes[nodeName("core/paragraph")];
      if (paragraph) tr = tr.insert(0, paragraph.create());
    }
    tr = tr.setSelection(TextSelection.near(tr.doc.resolve(1)));
    view.dispatch(tr.scrollIntoView());
    view.focus();
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Enter" && !event.isComposing) {
      event.preventDefault();
      toFirstBlock();
    }
  };

  const onPaste = (event: ClipboardEvent) => {
    event.preventDefault();
    const text = clean(event.clipboardData?.getData("text/plain") ?? "");
    document.execCommand("insertText", false, text);
  };

  return (
    <div class="npe-post-title-wrapper">
      <h1
        ref={element}
        class={`wp-block-post-title npe-post-title ${title.length === 0 ? "is-empty" : ""}`}
        contentEditable
        {...({ role: "textbox" } as object)}
        aria-label={__("CodeEditor.AddTitle")}
        aria-multiline="false"
        data-placeholder={__("CodeEditor.AddTitle")}
        spellcheck
        onInput={onInput}
        onKeyDown={onKeyDown}
        onPaste={onPaste}
        onFocus={() => app.ui.set({ sidebarTab: "post" })}
      />
    </div>
  );
}
