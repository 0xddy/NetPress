import { h, render } from "preact";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { DOMSerializer, type Node } from "prosemirror-model";
import { NodeSelection, Plugin, TextSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { TABLE_SETUP } from "../../schema/canvas";
import type { BlockDefinition } from "../../schema/definitions";
import { findById } from "../../serialize/ids";
import type { Codec } from "../../serialize/json";
import { createTableNode, requiresStructureSetup } from "../blocks";
import { applyColumnsPreset, INITIAL_COLUMNS_PRESETS } from "../columns";
import { canInsertChildren } from "../locks";
import "./structure-setup.css";

const MAX_TABLE_CELLS = 10000;

/** 插入时给画布内的第一个控件焦点。已有区块、镜像和撤销不抢焦点。 */
export function structureSetupFocusPlugin(): Plugin {
  return new Plugin({
    view() {
      return {
        update(view, previous) {
          const selection = view.state.selection;
          if (!view.editable || !(selection instanceof NodeSelection) || !requiresStructureSetup(selection.node)) return;
          const id = selection.node.attrs.id;
          if (typeof id !== "string" || findById(previous.doc, id)) return;
          const host = view.nodeDOM(selection.from);
          if (!(host instanceof HTMLElement)) return;
          const first = host.querySelector<HTMLElement>("[data-structure-first]");
          host.ownerDocument.defaultView?.requestAnimationFrame(() => {
            if (!view.isDestroyed && view.state.selection.eq(selection) && first?.isConnected) first.focus({ preventScroll: true });
          });
        },
      };
    },
  });
}

export class StructureView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM?: HTMLElement;
  private readonly setup?: HTMLElement;

  constructor(private readonly node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, codec: Codec, definition: BlockDefinition) {
    const doc = view.dom.ownerDocument;
    const native = DOMSerializer.renderSpec(doc, node.type.spec.toDOM!(node));
    this.dom = native.dom as HTMLElement;
    const table = node.attrs[TABLE_SETUP] === true;
    const pending = requiresStructureSetup(node);
    if (native.contentDOM && (!pending || table)) this.contentDOM = native.contentDOM;
    if (!pending) return;
    this.dom.classList.add("npe-structure-host");
    const box = this.setup = doc.createElement("div");
    box.className = `npe-structure-setup is-${table ? "table" : "columns"}`;
    box.contentEditable = "false";
    const header = doc.createElement("div");
    header.className = "npe-structure-setup__heading";
    const icon = doc.createElement("span");
    render(h(WpIcon, { name: table ? "table" : "columns" }), icon);
    header.append(icon, definition.title);
    const detail = doc.createElement("p");
    detail.className = "npe-structure-setup__detail";
    detail.textContent = table ? __("StructureSetup.TableDescription") : __("StructureSetup.ColumnsDescription");
    box.append(header, detail);
    box.addEventListener("keydown", event => {
      if (event.key !== "Escape") return;
      event.preventDefault();
      view.focus();
    });

    if (table) this.tableControls(doc, box, codec, definition);
    else this.columnControls(doc, box, codec);
    this.dom.prepend(box);
  }

  private live() {
    const pos = this.getPos();
    if (pos === undefined || this.view.isDestroyed || !this.view.editable) return null;
    const node = this.view.state.doc.nodeAt(pos);
    return node?.type === this.node.type && node.attrs.id === this.node.attrs.id && requiresStructureSetup(node) &&
      canInsertChildren(this.view.state, pos) ? { pos, node } : null;
  }

  private tableControls(doc: Document, box: HTMLElement, codec: Codec, definition: BlockDefinition) {
    const form = doc.createElement("form");
    form.className = "npe-structure-setup__controls";
    const number = (label: string) => {
      const field = doc.createElement("label");
      field.textContent = label;
      const input = doc.createElement("input");
      input.type = "number";
      input.min = "1";
      input.step = "1";
      input.value = "2";
      input.required = true;
      field.append(input);
      form.append(field);
      return input;
    };
    const cols = number(__("StructureSetup.ColumnCount"));
    const rows = number(__("StructureSetup.RowCount"));
    cols.dataset.structureFirst = "";
    const create = doc.createElement("button");
    create.type = "submit";
    create.textContent = __("StructureSetup.CreateTable");
    form.append(create);
    form.addEventListener("input", () => cols.setCustomValidity(""));
    form.addEventListener("submit", event => {
      event.preventDefault();
      event.stopPropagation();
      const current = this.live();
      if (!current) return;
      const height = rows.valueAsNumber;
      const width = cols.valueAsNumber;
      if (!form.reportValidity()) return;
      if (height * width > MAX_TABLE_CELLS) {
        cols.setCustomValidity(sprintf(__("StructureSetup.TableSizeLimit"), MAX_TABLE_CELLS));
        cols.reportValidity();
        return;
      }
      const table = createTableNode(codec, definition, height, width, { ...current.node.attrs, [TABLE_SETUP]: false });
      if (!table) return;
      const tr = closeHistory(this.view.state.tr).replaceWith(current.pos, current.pos + current.node.nodeSize, table);
      tr.setSelection(TextSelection.create(tr.doc, current.pos + 3));
      this.view.dispatch(tr.scrollIntoView());
      this.view.focus();
    });
    box.append(form);
  }

  private columnControls(doc: Document, box: HTMLElement, codec: Codec) {
    const options = doc.createElement("div");
    options.className = "npe-structure-setup__options";
    options.setAttribute("role", "group");
    options.setAttribute("aria-label", __("StructureSetup.ColumnsDescription"));
    for (const preset of INITIAL_COLUMNS_PRESETS) {
      const choice = doc.createElement("button");
      choice.type = "button";
      choice.title = preset.label;
      choice.setAttribute("aria-label", preset.label);
      if (preset.id === "100") choice.dataset.structureFirst = "";
      const diagram = doc.createElement("span");
      diagram.setAttribute("aria-hidden", "true");
      diagram.className = "npe-structure-setup__diagram";
      for (const part of preset.proportions) {
        const cell = doc.createElement("i");
        cell.style.flexGrow = String(part);
        diagram.append(cell);
      }
      choice.append(diagram, preset.proportions.join(" / "));
      // 鼠标按下时保留画布焦点，避免手机顶栏换行把选项移出指针。
      choice.addEventListener("mousedown", event => event.preventDefault());
      choice.addEventListener("click", () => {
        const current = this.live();
        if (current && applyColumnsPreset(codec, preset, current.pos)(this.view.state, this.view.dispatch)) this.view.focus();
      });
      options.append(choice);
    }
    box.append(options);
  }

  update(node: Node): boolean {
    // 同一壳的选区与装饰变化保留控件焦点；历史恢复空壳时重建画布入口。
    return node.sameMarkup(this.node) && requiresStructureSetup(node) === requiresStructureSetup(this.node);
  }

  stopEvent(event: Event): boolean {
    return event.target instanceof globalThis.Node && this.setup?.contains(event.target) === true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    return this.setup?.contains(record.target) === true;
  }
}
