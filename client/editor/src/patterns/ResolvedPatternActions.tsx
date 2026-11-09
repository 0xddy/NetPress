import { __ } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { Button } from "../app/components/Button";
import type { MenuEntry } from "../app/components/DropdownMenu";
import { Modal } from "../app/components/Modal";
import { setBlockMarkup } from "../canvas/blocks";
import { blockEditingMode, sectionMetadata } from "../canvas/editing-mode";
import { EXTRA_ATTRS } from "../schema/schema";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import "./patterns.css";

/** 已展开样板是独立区块。分离只清除来源，保留自定义名称和其余元数据。 */
export function useResolvedPatternActions(store: EditorStore, patternsUrl?: string | null) {
  const { view } = store.canvas;
  const [request, setRequest] = useState<{ id: string; pattern: string } | null>(null);
  const close = () => setRequest(null);
  const items = (node: Node, pos: number): readonly MenuEntry[] => {
    const { id } = node.attrs;
    const pattern = sectionMetadata(node).patternName;
    if (typeof id !== "string" || typeof pattern !== "string" || !pattern ||
      !view.editable || blockEditingMode(view.state, pos) !== "default") return [];
    return [
      { id: "detach-resolved-pattern", label: __("Segments.Detach"), onSelect: () => setRequest({ id, pattern }) },
      ...(patternsUrl ? [{ id: "manage-patterns", label: __("MoreMenu.ManagePatterns"), href: patternsUrl }] : []),
    ];
  };
  const confirm = () => {
    close();
    if (!request || view.isDestroyed || !view.editable) return;
    const { state } = view;
    const target = findById(state.doc, request.id);
    if (!target || blockEditingMode(state, target.pos) !== "default") return;
    const { patternName, ...metadata } = sectionMetadata(target.node);
    if (patternName !== request.pattern) return;
    const attrs = { ...target.node.attrs };
    if (attrs.metadata != null) attrs.metadata = metadata;
    else attrs[EXTRA_ATTRS] = { ...attrs[EXTRA_ATTRS], metadata };
    view.dispatch(setBlockMarkup(closeHistory(state.tr), target.pos, attrs));
  };
  const dialog = request && <Modal title={__("Pattern.DetachTitle")} size="medium" class="npe-pdlg" onClose={close}>
    <p>{__("Pattern.DetachResolvedHelp")}</p>
    <div class="npe-pdlg__actions">
      <Button variant="tertiary" label={__("Common.Cancel")} onClick={close}>{__("Common.Cancel")}</Button>
      <Button variant="primary" label={__("Pattern.DetachConfirm")} onClick={confirm}>{__("Pattern.DetachConfirm")}</Button>
    </div>
  </Modal>;
  return { items, dialog };
}
