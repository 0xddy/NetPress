import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { FieldEdit, textField } from "./field-edits";

export interface BoundTextSource {
  read(): string | undefined;
  editable(): boolean;
  edits(value: string): Readonly<Record<string, string>> | undefined;
}

/** 同一元框文本控件是所有绑定区块的值源；浏览器负责光标与 IME，正文不接收输入。 */
export class BoundFieldText {
  readonly dom = document.createElement("span");
  private composing = false;
  private group = 0;
  private lastInput = 0;

  constructor(
    private readonly view: EditorView,
    getPos: () => number | undefined,
    private readonly form: HTMLFormElement,
    readonly key: string,
    private readonly canEdit: () => boolean,
    private readonly source?: BoundTextSource,
  ) {
    const input = textField(form, key);
    this.dom.contentEditable = "plaintext-only";
    this.dom.dataset.npBoundField = key;
    this.dom.setAttribute("role", "textbox");
    this.dom.setAttribute("aria-label", input?.labels?.[0]?.textContent?.trim() || key);
    this.dom.setAttribute(
      "aria-multiline",
      String(!!source || input instanceof HTMLTextAreaElement),
    );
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
      } else if (event.key === "Enter" && !source && input instanceof HTMLInputElement) {
        event.preventDefault();
      }
    };
    form.addEventListener("input", this.sync);
    form.addEventListener("change", this.sync);
  }

  destroy() {
    this.form.removeEventListener("input", this.sync);
    this.form.removeEventListener("change", this.sync);
  }

  readonly sync = () => {
    const input = textField(this.form, this.key);
    const value = this.source ? this.source.read() : input?.value;
    const editable = this.editable();
    this.dom.contentEditable = editable ? "plaintext-only" : "false";
    this.dom.setAttribute("aria-readonly", String(!editable));
    if (value !== undefined && !this.composing && this.value !== value)
      this.dom.textContent = value;
    this.dom.toggleAttribute("data-np-field-empty", !this.value);
  };

  private editable() {
    return this.canEdit() && (!this.source || this.source.editable());
  }

  private get value() {
    if (this.dom.childNodes.length === 1 && this.dom.firstChild?.nodeName === "BR") return "";
    return this.dom.innerText ?? this.dom.textContent ?? "";
  }

  private commit() {
    const input = textField(this.form, this.key);
    if (!this.editable() || (!this.source && !input)) {
      this.sync();
      return;
    }
    const next =
      !this.source && input instanceof HTMLInputElement
        ? this.value.replace(/[\r\n]/g, "")
        : this.value;
    const edits = this.source ? this.source.edits(next) : { [this.key]: next };
    if (!edits || typeof edits !== "object" || Array.isArray(edits)) {
      this.sync();
      return;
    }
    // 先验证全部字段，再创建任何步骤；模块不能用混合合法/非法键做部分写入。
    const changes: FieldEdit[] = [];
    try {
      for (const [key, value] of Object.entries(edits)) {
        const target = textField(this.form, key);
        if (!target || typeof value !== "string") {
          this.sync();
          return;
        }
        const normalized =
          target instanceof HTMLInputElement ? value.replace(/[\r\n]/g, "") : value;
        if (target.value !== normalized) changes.push(new FieldEdit(key, target.value, normalized));
      }
    } catch {
      this.sync();
      return;
    }
    if (!changes.length) {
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
    this.view.dispatch(tr.setMeta("composition", `npField:${this.key}:${this.group}`));
  }
}
