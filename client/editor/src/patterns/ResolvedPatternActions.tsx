import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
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
import { canDetachPattern, DetachPatternDialog } from "./DetachPatternDialog";
import { isPatternRef } from "./commands";
import { usePatternInfo } from "./reference-info";
import "./patterns.css";

type DetachRequest = {
  readonly id: string;
  readonly opener?: HTMLElement | undefined;
  readonly closeMenu?: (() => void) | undefined;
} & ({ readonly pattern: string } | { readonly ref: number; readonly pos: number });

export function isPatternBlock(node: Node | null | undefined): boolean {
  return !!node && (isPatternRef(node) || !!sectionMetadata(node).patternName);
}

/** 画布和列表共用样板选项；展开样板分离只清除来源。 */
export function usePatternActions(store: EditorStore, selected: Node | null, announce: (message: string) => void, patternsUrl?: string | null) {
  const { view } = store.canvas;
  const ref = selected && isPatternRef(selected) && Number.isSafeInteger(selected.attrs.ref) ? selected.attrs.ref as number : 0;
  const source = usePatternInfo(store, ref);
  const [request, setRequest] = useState<DetachRequest | null>(null);
  const close = () => setRequest(null);
  const selectedId = selected?.attrs.id;
  useLayoutEffect(() => {
    setRequest(current => current && "ref" in current && (current.id !== selectedId || current.ref !== ref) ? null : current);
  }, [store, selectedId, ref]);
  const items = (node: Node, pos: number): readonly MenuEntry[] => {
    const { id } = node.attrs;
    const pattern = sectionMetadata(node).patternName;
    if (typeof id !== "string" || !view.editable || blockEditingMode(view.state, pos) !== "default") return [];
    const synced = ref > 0 && source?.canEdit === true && isPatternRef(node) && node.attrs.ref === ref;
    if (!synced && (typeof pattern !== "string" || !pattern)) return [];
    const canDetach = synced ? canDetachPattern(store, pos) : true;
    return [
      ...(canDetach ? [{
        id: "detach-pattern", label: __("Segments.Detach"), closeOnSelect: false, hasPopup: "dialog" as const,
        onSelect: (opener?: HTMLElement, closeMenu?: () => void) => setRequest(synced
          ? { id, ref, pos, opener, closeMenu } : { id, pattern: String(pattern), opener, closeMenu }),
      }] : []),
      ...(patternsUrl ? [{ id: "manage-patterns", label: __("MoreMenu.ManagePatterns"), href: patternsUrl }] : []),
    ];
  };
  const confirm = () => {
    close();
    if (!request || !("pattern" in request) || view.isDestroyed || !view.editable) return;
    const { state } = view;
    const target = findById(state.doc, request.id);
    if (!target || blockEditingMode(state, target.pos) !== "default") return;
    const { patternName, ...metadata } = sectionMetadata(target.node);
    if (patternName !== request.pattern) return;
    const attrs = { ...target.node.attrs };
    if (attrs.metadata != null) attrs.metadata = metadata;
    else attrs[EXTRA_ATTRS] = { ...attrs[EXTRA_ATTRS], metadata };
    view.dispatch(setBlockMarkup(closeHistory(state.tr), target.pos, attrs));
    request.closeMenu?.();
  };
  const dialog = request && ("ref" in request ? <DetachPatternDialog key={`${request.id}:${request.ref}`} store={store}
    id={request.id} ref={request.ref} pos={request.pos} announce={announce} opener={request.opener ?? null}
    onClose={detached => { close(); if (detached) request.closeMenu?.(); }} /> :
    <Modal title={__("Pattern.DetachTitle")} size="medium" class="npe-pdlg" onClose={close}>
    <p>{__("Pattern.DetachResolvedHelp")}</p>
    <div class="npe-pdlg__actions">
      <Button variant="tertiary" label={__("Common.Cancel")} onClick={close}>{__("Common.Cancel")}</Button>
      <Button variant="primary" label={__("Pattern.DetachConfirm")} onClick={confirm}>{__("Pattern.DetachConfirm")}</Button>
    </div>
  </Modal>);
  return { items, dialog };
}
