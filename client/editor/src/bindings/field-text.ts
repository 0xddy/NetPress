import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { fieldChanges, textField, type FieldEdit } from "./field-edits";

export interface BoundTextSource {
  read(): string | undefined;
  editable(): boolean;
  edits(value: string): Readonly<Record<string, string>> | undefined;
  resetEdits?(): Readonly<Record<string, string | undefined>> | undefined;
}

export interface FieldTextPort {
  readonly key: string;
  readonly label: string;
  readonly multiline: boolean;
  readonly placeholder?: string;
  read(): string | undefined;
  editable(): boolean;
  steps(value: string): readonly FieldEdit[] | undefined;
  subscribe(update: () => void): () => void;
}

export function formFieldText(
  form: HTMLFormElement,
  key: string,
  source: BoundTextSource,
  label?: { label: string; placeholder: string },
): FieldTextPort {
  return {
    key,
    label: label?.label ?? (textField(form, key)?.labels?.[0]?.textContent?.trim() || key),
    ...(label && { placeholder: label.placeholder }),
    multiline: true,
    read: () => source.read(),
    editable: () => source.editable(),
    steps: (value) => fieldChanges(form, source.edits(value)),
    subscribe(update) {
      form.addEventListener("input", update);
      form.addEventListener("change", update);
      return () => {
        form.removeEventListener("input", update);
        form.removeEventListener("change", update);
      };
    },
  };
}

/** 浏览器处理绑定值的光标与 IME，正文只保留作者回退。 */
export class BoundFieldText {
  readonly dom = document.createElement("span");
  private readonly unsubscribe: () => void;
  private composing = false;
  private group = 0;
  private lastInput = 0;

  constructor(
    private readonly view: EditorView,
    getPos: () => number | undefined,
    private readonly port: FieldTextPort,
    private readonly canEdit: () => boolean,
  ) {
    this.dom.contentEditable = "plaintext-only";
    this.dom.dataset.npBoundField = port.key;
    this.dom.setAttribute("role", "textbox");
    this.dom.setAttribute("aria-label", port.label);
    if (port.placeholder) this.dom.dataset.placeholder = port.placeholder;
    this.dom.setAttribute("aria-multiline", String(port.multiline));
    this.sync();
    this.dom.onfocus = () => {
      const pos = getPos();
      if (
        pos !== undefined &&
        !(view.state.selection instanceof NodeSelection && view.state.selection.from === pos)
      )
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
      this.lastInput = 0;
    };
    this.dom.oninput = () => {
      this.dom.toggleAttribute("data-np-field-empty", !this.value);
      if (!this.composing) this.commit();
    };
    this.dom.onbeforeinput = (event) => {
      if (!this.editable()) event.preventDefault();
    };
    this.dom.addEventListener("compositionstart", () => {
      this.composing = true;
    });
    this.dom.addEventListener("compositionend", () => {
      this.composing = false;
      this.commit();
    });
    this.dom.onkeydown = (event) => {
      if (event.isComposing) return;
      const mod = (event.ctrlKey || event.metaKey) && !event.altKey;
      const keyName = event.key.toLowerCase();
      if (mod && (keyName === "z" || keyName === "y")) {
        event.preventDefault();
        event.stopPropagation();
        (keyName === "y" || event.shiftKey ? redo : undo)(view.state, view.dispatch);
        this.lastInput = 0;
      } else if (event.key === "Escape") {
        event.preventDefault();
        view.focus();
      } else if (event.key === "Enter" && !port.multiline) {
        event.preventDefault();
      }
    };
    this.unsubscribe = port.subscribe(this.sync);
  }

  destroy() {
    this.unsubscribe();
  }

  readonly sync = () => {
    const value = this.port.read();
    const editable = this.editable();
    this.dom.contentEditable = editable ? "plaintext-only" : "false";
    if (this.port.placeholder) this.dom.tabIndex = editable ? 0 : -1;
    this.dom.setAttribute("aria-readonly", String(!editable));
    if (value !== undefined && !this.composing && this.value !== value)
      this.dom.textContent = value;
    this.dom.toggleAttribute("data-np-field-empty", !this.value);
  };

  private editable() {
    return this.canEdit() && this.port.editable();
  }

  private get value() {
    if (this.dom.childNodes.length === 1 && this.dom.firstChild?.nodeName === "BR") return "";
    return this.dom.innerText ?? this.dom.textContent ?? "";
  }

  private commit() {
    if (!this.editable()) {
      this.sync();
      return;
    }
    const next = this.port.multiline ? this.value : this.value.replace(/[\r\n]/g, "");
    const changes = this.port.steps(next);
    if (!changes?.length) {
      this.sync();
      return;
    }
    const tr = this.view.state.tr;
    const now = Date.now();
    if (now - this.lastInput > 500) {
      closeHistory(tr);
      this.group++;
    }
    this.lastInput = now;
    for (const change of changes) tr.step(change);
    this.view.dispatch(tr.setMeta("composition", `npField:${this.port.key}:${this.group}`));
  }
}
