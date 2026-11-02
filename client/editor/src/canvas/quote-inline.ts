/** 引文字段的独立 PM：只容纳文字与既有行内标记，历史由父文档统一管理。 */
import { toggleMark } from "prosemirror-commands";
import { closeHistory, redo, undo } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import { Schema, Slice, type Fragment, type Node } from "prosemirror-model";
import { EditorState, TextSelection, type Command } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import { quoteCitationText } from "../schema/schema";
import { codeInlineFragment } from "../serialize/inline";
import { supportedInline } from "./figure-html";
import { notifyQuoteFormat } from "./quote-format";

export class QuoteInlineEditor {
  readonly view: EditorView;
  private node: Node;
  private shown = false;

  constructor(
    readonly dom: HTMLElement,
    private readonly owner: EditorView,
    node: Node,
    private readonly onFocus: () => void,
    private readonly onChange: () => void,
  ) {
    this.node = node;
    const schema = new Schema({
      nodes: { doc: { content: "text*", whitespace: "pre" }, text: {} },
      marks: owner.state.schema.spec.marks,
    });
    const parentHistory =
      (command: Command): Command =>
      () =>
        command(owner.state, owner.dispatch, owner);
    const link: Command = () => {
      this.notify("link");
      return true;
    };
    const exit: Command = () => {
      owner.focus();
      this.notify("close");
      return true;
    };
    this.view = new EditorView(
      { mount: dom },
      {
        state: EditorState.create({
          doc: schema.topNodeType.create(null, this.fragment(schema)),
          plugins: [
            keymap({
              "Mod-b": toggleMark(schema.marks.strong!),
              "Mod-i": toggleMark(schema.marks.em!),
              "Mod-u": toggleMark(schema.marks.underline!),
              "Mod-k": link,
              "Mod-z": parentHistory(undo),
              "Shift-Mod-z": parentHistory(redo),
              "Mod-y": parentHistory(redo),
              Enter: (state, dispatch) => {
                dispatch?.(state.tr.insertText("\n"));
                return true;
              },
              Tab: exit,
              Escape: exit,
            }),
          ],
        }),
        editable: () => !bindingsOf(this.node).citation,
        attributes: { role: "textbox", "aria-multiline": "true" },
        dispatchTransaction: (tr) => {
          if (!this.view.editable && (tr.docChanged || tr.storedMarksSet)) return;
          const previous = this.view.state.doc;
          this.view.updateState(this.view.state.apply(tr));
          if (!this.view.state.doc.eq(previous)) this.onChange();
          this.notify("selection");
        },
        handleDOMEvents: {
          keydown: (_view, event) => {
            if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k")
              event.stopPropagation();
            return false;
          },
          focus: () => {
            if (!this.view.editable) return false;
            owner.dispatch(closeHistory(owner.state.tr).setMeta("addToHistory", false));
            this.onFocus();
            this.notify("selection");
            return false;
          },
          blur: () => {
            queueMicrotask(() => this.checkFocus());
            return false;
          },
        },
        handlePaste: (view, event) => {
          const html = event.clipboardData?.getData("text/html") ?? "";
          const template = document.createElement("template");
          template.innerHTML = html;
          if (
            html &&
            !template.content.querySelector("br") &&
            Array.from(template.content.childNodes).every(supportedInline)
          ) {
            const text = template.content.textContent ?? "";
            const fragment = codeInlineFragment(schema, schema.topNodeType.create(), text, html);
            view.dispatch(view.state.tr.replaceSelection(new Slice(fragment, 0, 0)));
          } else
            view.dispatch(
              view.state.tr.insertText(event.clipboardData?.getData("text/plain") ?? ""),
            );
          return true;
        },
        handleDrop: (view, event) => {
          view.dispatch(view.state.tr.insertText(event.dataTransfer?.getData("text/plain") ?? ""));
          return true;
        },
      },
    );
    dom.ownerDocument.addEventListener("focusin", this.focusChanged);
    dom.ownerDocument.addEventListener("pointerdown", this.pointerDown);
  }

  private fragment(schema: Schema): Fragment {
    const text = quoteCitationText(this.node);
    return codeInlineFragment(
      schema,
      schema.topNodeType.create(),
      text,
      this.node.attrs.citationFormat === "html" ? this.node.attrs.citation : null,
    );
  }

  update(node: Node): void {
    this.node = node;
    const view = this.view;
    const next = this.fragment(view.state.schema);
    if (!view.composing && !next.eq(view.state.doc.content)) {
      const tr = view.state.tr.replaceWith(0, view.state.doc.content.size, next);
      const end = tr.doc.content.size;
      tr.setSelection(
        TextSelection.create(
          tr.doc,
          Math.min(view.state.selection.anchor, end),
          Math.min(view.state.selection.head, end),
        ),
      );
      view.updateState(view.state.apply(tr));
    }
    view.setProps({ editable: () => !bindingsOf(this.node).citation });
    if (!view.editable || this.dom.hidden) this.notify("close");
  }

  private notify(action: "selection" | "link" | "close"): void {
    if (this.view.isDestroyed || (action !== "close" && !this.view.editable)) return;
    if (action === "close" && !this.shown) return;
    this.shown = action !== "close";
    notifyQuoteFormat(this.owner, { blockId: this.node.attrs.id, view: this.view, action });
  }

  private related(target: EventTarget | null): boolean {
    return (
      target instanceof globalThis.Node &&
      (this.dom.contains(target) ||
        (target instanceof Element && !!target.closest(".npe-quote-format-toolbar")))
    );
  }

  private checkFocus(): void {
    if (!this.related(this.dom.ownerDocument.activeElement)) this.notify("close");
  }
  private readonly focusChanged = () => this.checkFocus();
  private readonly pointerDown = (event: Event) => {
    if (!this.related(event.target)) this.notify("close");
  };

  destroy(): void {
    this.notify("close");
    this.dom.ownerDocument.removeEventListener("focusin", this.focusChanged);
    this.dom.ownerDocument.removeEventListener("pointerdown", this.pointerDown);
    this.view.destroy();
  }
}
