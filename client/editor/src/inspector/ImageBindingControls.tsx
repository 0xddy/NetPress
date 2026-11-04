/** 图片替代文本仍使用真实侧栏 textarea，绑定时读写来源而保留区块回退。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingControl, stageBindingValue } from "../bindings/control";
import { bindingsOf } from "../bindings/service";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { FieldFrame } from "./controls";

export function ImageBindingControls({
  store,
  node,
  prefix,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
}) {
  if (!bindingsOf(node).alt || node.attrs.isDecorative === true) return null;
  const canvas = store.canvas;
  const source = bindingControl(
    canvas,
    node,
    () => findById(canvas.view.state.doc, String(node.attrs.id))?.pos,
    "alt",
  );
  const value = source?.read() ?? "";
  const id = `${prefix}-alt`;
  return (
    <FieldFrame id={id} label={__("Common.AlternativeText")}>
      <textarea
        id={id}
        class="np-textarea npe-ta"
        value={value}
        readOnly={!source?.editable()}
        onInput={(event) => {
          const tr = closeHistory(canvas.view.state.tr);
          if (!stageBindingValue(tr, canvas.bindingForm, source, event.currentTarget.value)) {
            event.currentTarget.value = source?.read() ?? "";
            return;
          }
          canvas.view.dispatch(tr);
        }}
      />
    </FieldFrame>
  );
}
