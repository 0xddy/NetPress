/** 外层只负责按钮组布局，内层继续交给 ProseMirror 编辑文字和绘制外观。 */
import { __, type ThemePreset } from "@netpress/editor-sdk";
import { DOMSerializer, type Node } from "prosemirror-model";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { buttonWidthStyle } from "../../schema/layout";

const palettes = new WeakMap<EditorView, readonly ThemePreset[]>();
const buttons = new WeakMap<EditorView, Set<ButtonView>>();

export function setButtonWidths(
  view: EditorView,
  presets: readonly ThemePreset[] | undefined,
): void {
  if (presets) palettes.set(view, presets);
  else palettes.delete(view);
  for (const button of buttons.get(view) ?? []) button.refresh();
}

export class ButtonView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;

  constructor(
    private node: Node,
    private readonly view: EditorView,
  ) {
    const rendered = DOMSerializer.renderSpec(document, node.type.spec.toDOM!(node));
    this.dom = rendered.dom as HTMLElement;
    this.contentDOM = rendered.contentDOM!;
    this.contentDOM.addEventListener("click", (event) => event.preventDefault());
    this.contentDOM.dataset.placeholder = __("Decorations.ButtonText");
    let views = buttons.get(view);
    if (!views) buttons.set(view, (views = new Set()));
    views.add(this);
    this.refresh();
  }

  refresh(): void {
    const style = buttonWidthStyle(this.node.attrs.buttonWidth, palettes.get(this.view), true);
    for (const property of ["--np-button-width", "--np-button-vertical", "--np-button-basis"])
      this.dom.style.removeProperty(property);
    for (const entry of style?.split(";") ?? []) {
      const colon = entry.indexOf(":");
      this.dom.style.setProperty(entry.slice(0, colon), entry.slice(colon + 1));
    }
  }

  update(node: Node): boolean {
    if (!node.sameMarkup(this.node)) return false;
    this.node = node;
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    return (
      record.type === "attributes" &&
      (record.target === this.dom || record.target === this.contentDOM)
    );
  }

  destroy(): void {
    buttons.get(this.view)?.delete(this);
  }
}
