/**
 * 画布里的标题（照 WordPress 的 PostTitle）：一个可编辑的 h1，样式跟主题（在 .npe-canvas 作用域里，主题的 h1 规则管得到），
 * 空着时显示「添加标题」。只收纯文本：粘贴去格式、换行压成空格；回车跳到正文第一个区块（不是空段落就在最前面插一个）。
 * 聚焦时设置栏切回「文章」标签。
 */
import { __ } from "@netpress/editor-sdk";
import { editPostText, closePostTextHistory, postTextHistoryKey } from "../../canvas/post-text";
import { TextSelection } from "prosemirror-state";
import { useLayoutEffect, useRef } from "preact/hooks";
import { isEmptyParagraph } from "../../canvas/blocks";
import { nodeName } from "../../schema/schema";
import { useApp, usePost } from "../services";

function clean(text: string): string {
  return text.replace(/[\r\n]+/g, " ");
}

/** 标题。 */
export function PostTitle({ templateLevel }: { readonly templateLevel?: number } = {}) {
  const app = useApp();
  usePost(app.post);
  const title = app.post.current().title;
  const element = useRef<HTMLElement>(null);
  const composing = useRef(false);

  // 草稿同步和共同历史撤销需要对齐 DOM；合成输入期间保留浏览器候选。
  useLayoutEffect(() => {
    const el = element.current;
    if (!el || composing.current) return;
    if (el.textContent !== title) {
      const focused = document.activeElement === el;
      el.textContent = title;
      if (focused) document.getSelection()?.collapse(el, el.childNodes.length);
    }
  }, [title]);

  const onInput = () => {
    const el = element.current;
    if (!el || composing.current) return;
    const text = clean(el.textContent ?? "");
    const canvas = app.store.canvas;
    if (canvas.postText) editPostText(canvas.view, canvas.postText, "title", text);
    else app.post.edit({ title: text });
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
    if (app.store.canvas.postText && postTextHistoryKey(app.store.canvas.view, event)) return;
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

  const Tag = (["p", "h1", "h2", "h3", "h4", "h5", "h6"] as const)[templateLevel ?? 1] ?? "h1";
  const heading = (
      <Tag
        ref={(heading: HTMLElement | null) => { element.current = heading; }}
        class={`wp-block-post-title npe-post-title ${title.length === 0 ? "is-empty" : ""}`}
        contentEditable
        {...({ role: "textbox" } as object)}
        aria-label={__("CodeEditor.AddTitle")}
        aria-multiline="false"
        data-placeholder={__("CodeEditor.AddTitle")}
        spellcheck
        onInput={onInput}
        onCompositionStart={() => { composing.current = true; }}
        onCompositionEnd={() => { composing.current = false; onInput(); }}
        onKeyDown={onKeyDown}
        onPaste={onPaste}
        onFocus={() => {
          closePostTextHistory(app.store.canvas.view);
          app.store.setBlockSelectionActive(false);
          app.ui.set({ sidebarTab: "post" });
        }}
      />
  );
  return templateLevel === undefined ? <div class="npe-post-title-wrapper">{heading}</div> : heading;
}
