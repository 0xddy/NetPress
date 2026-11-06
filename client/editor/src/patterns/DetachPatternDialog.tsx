/** 侧栏与工具栏共用的样板拆分确认及异步守卫。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { bindingsOf } from "../bindings/service";
import { canInsertChildren, canRemoveBlock } from "../canvas/locks";
import { closeHistory } from "prosemirror-history";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import type { EditorStore } from "../ui/store";
import { detachPatternRef, findPatternRef } from "./commands";
import "./patterns.css";

export interface DetachPatternDialogProps {
  readonly store: EditorStore;
  readonly id: unknown;
  readonly ref: number;
  readonly pos: number;
  readonly onClose: () => void;
  readonly announce: (text: string) => void;
}

/** 拆分前后的结构权限与绑定保护共用同一判断。 */
export function canDetachPattern(store: EditorStore, at: number): boolean {
  const { view, patterns } = store.canvas;
  if (view.isDestroyed || !view.editable || !patterns.available || at < 0 || at >= view.state.doc.content.size) return false;
  const node = view.state.doc.nodeAt(at);
  const resolved = view.state.doc.resolve(at);
  return !!node && !Object.keys(bindingsOf(node)).length && canRemoveBlock(view.state.doc, at)
    && canInsertChildren(view.state.doc, resolved.depth > 0 ? resolved.before() : null);
}

/** 取消不读取样板；确认后才加载，并在写入前重新核对当前目标。 */
export function DetachPatternDialog({ store, id, ref, pos, onClose, announce }: DetachPatternDialogProps) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const lifetime = useRef(0);
  const pending = useRef(false);
  useLayoutEffect(() => {
    lifetime.current++;
    pending.current = false;
    setBusy(false);
    setError(null);
    return () => { lifetime.current++; };
  }, [store, id, ref, pos]);
  const close = () => {
    // 点击取消立即作废请求，不能等待父组件下一次渲染才拒绝旧回包。
    lifetime.current++;
    onClose();
  };
  const confirm = async () => {
    if (pending.current) return;
    const { view, codec, patterns } = store.canvas;
    if (view.isDestroyed || !view.editable) return;
    const before = findPatternRef(view.state.doc, id, ref, pos);
    if (before === null || !canDetachPattern(store, before)) return;
    pending.current = true;
    const generation = lifetime.current;
    setBusy(true); setError(null);
    try {
      const tree = await patterns.read(ref);
      if (generation !== lifetime.current || view.isDestroyed) return;
      const current = findPatternRef(view.state.doc, id, ref, pos);
      if (!view.editable || current === null || !canDetachPattern(store, current) || !detachPatternRef(codec, current, tree)(view.state, tr => view.dispatch(closeHistory(tr))))
        throw new Error(__("Segments.CouldNotDetachFromSync"));
      announce(sprintf(__("Segments.DetachedFromSyncAndReplacedWithBlocks"), Math.max(1, tree.blocks.length)));
      close(); view.focus();
    } catch (failure) {
      if (generation === lifetime.current) setError(sprintf(__("Segments.CouldNotDetachThePattern"), failure instanceof Error ? failure.message : __("Segments.CouldNotRetrieveTheOriginalPattern")));
    } finally {
      if (generation === lifetime.current) { pending.current = false; setBusy(false); }
    }
  };
  return <Modal title={__("Pattern.DetachTitle")} size="small" class="npe-pdlg" onClose={close}>
    <p>{__("Pattern.DetachHelp")}</p>
    {error && <p role="alert" class="npe-pdlg__error">{error}</p>}
    <div class="npe-pdlg__actions">
      <Button variant="tertiary" label={__("Common.Cancel")} onClick={close}>{__("Common.Cancel")}</Button>
      <Button variant="primary" label={__("Pattern.DetachConfirm")} disabled={busy} busy={busy} onClick={() => void confirm()}>{__("Pattern.DetachConfirm")}</Button>
    </div>
  </Modal>;
}
