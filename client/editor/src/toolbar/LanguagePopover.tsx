/** 语言标记使用独立表单，输入期间保留打开时的正文或出处选区。 */
import { __ } from "@netpress/editor-sdk";
import { useCallback, useId, useState } from "preact/hooks";
import { toggleMark } from "prosemirror-commands";
import type { EditorView } from "prosemirror-view";
import { Popover } from "../app/components/Popover";
import "./language-popover.css";

export function LanguagePopover(props: {
  readonly view: EditorView;
  readonly anchor: HTMLElement | null;
  readonly class?: string | undefined;
  readonly onClose: () => void;
}) {
  const [selection] = useState(props.view.state);
  const [lang, setLang] = useState("");
  const [dir, setDir] = useState("ltr");
  const id = useId();
  const anchorRect = useCallback(() => {
    const view = props.view;
    if (!view.isDestroyed && view.state.doc.eq(selection.doc)) {
      try {
        const from = view.domAtPos(selection.selection.from);
        const to = view.domAtPos(selection.selection.to);
        const range = view.dom.ownerDocument.createRange();
        range.setStart(from.node, from.offset);
        range.setEnd(to.node, to.offset);
        const rect = range.getBoundingClientRect?.();
        if (rect && (rect.width || rect.height)) return rect;
        const start = view.coordsAtPos(selection.selection.from);
        const end = view.coordsAtPos(selection.selection.to, -1);
        const left = Math.min(start.left, end.left),
          top = Math.min(start.top, end.top);
        return new DOMRect(
          left,
          top,
          Math.max(start.right, end.right) - left,
          Math.max(start.bottom, end.bottom) - top,
        );
      } catch {
        // 尚未排版时按编辑区域定位，不回退到「更多」按钮。
      }
    }
    return view.dom.getBoundingClientRect();
  }, [props.view, selection]);
  const close = () => {
    if (!props.view.isDestroyed && props.view.state.doc.eq(selection.doc))
      props.view.dispatch(props.view.state.tr.setSelection(selection.selection));
    props.onClose();
    if (!props.view.isDestroyed) props.view.focus();
  };
  return (
    <Popover
      anchor={props.anchor}
      anchorRect={anchorRect}
      role="dialog"
      label={__("Common.Language")}
      class={props.class}
      onClose={close}
      width={240}
    >
      <form
        class="npe-language"
        onSubmit={(event) => {
          event.preventDefault();
          const view = props.view;
          const type = view.state.schema.marks.language;
          if (!view.isDestroyed && type && view.state.doc.eq(selection.doc)) {
            view.dispatch(view.state.tr.setSelection(selection.selection));
            toggleMark(type, { lang: lang.trim(), dir })(view.state, view.dispatch);
          }
          close();
        }}
      >
        <div class="npe-language__field">
          <label for={id}>{__("Common.Language")}</label>
          <input
            id={id}
            class="np-input"
            type="text"
            value={lang}
            aria-describedby={`${id}-help`}
            onInput={(event) => setLang(event.currentTarget.value)}
          />
          <p id={`${id}-help`}>{__("BlockFormats.LanguageHelp")}</p>
        </div>
        <div class="npe-language__field">
          <label for={`${id}-dir`}>{__("BlockFormats.TextDirection")}</label>
          <select
            id={`${id}-dir`}
            class="np-select"
            value={dir}
            onChange={(event) => setDir(event.currentTarget.value)}
          >
            <option value="ltr">{__("BlockFormats.LeftToRight")}</option>
            <option value="rtl">{__("BlockFormats.RightToLeft")}</option>
          </select>
        </div>
        <button type="submit" class="np-btn np-btn--primary">
          {__("Linktoolbar.Apply")}
        </button>
      </form>
    </Popover>
  );
}
