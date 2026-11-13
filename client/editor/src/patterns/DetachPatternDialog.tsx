/** 侧栏与工具栏共用的样板拆分确认及异步守卫。 */
import { __, sprintf, type BlockTree } from "@netpress/editor-sdk";
import { bindingsOf } from "../bindings/service";
import { blockEditingMode } from "../canvas/editing-mode";
import { canInsertChildren, canRemoveBlock } from "../canvas/locks";
import { closeHistory } from "prosemirror-history";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import type { EditorStore } from "../ui/store";
import { detachPatternRef, findPatternRef, isPatternRef } from "./commands";
import "./patterns.css";

export interface DetachPatternDialogProps {
  readonly store: EditorStore;
  readonly id: unknown;
  readonly ref: number;
  readonly pos: number;
  readonly onClose: (detached: boolean) => void;
  readonly announce: (text: string) => void;
  readonly opener?: HTMLElement | null;
}

/** 拆分前后的结构权限与绑定保护共用同一判断。 */
export function canDetachPattern(store: EditorStore, at: number): boolean {
  const { view, patterns } = store.canvas;
  if (view.isDestroyed || !view.editable || !patterns.available || at < 0 || at >= view.state.doc.content.size) return false;
  const node = view.state.doc.nodeAt(at);
  const resolved = view.state.doc.resolve(at);
  return !!node && isPatternRef(node) && blockEditingMode(view.state, at) === "default" &&
    !Object.keys(bindingsOf(node)).length && canRemoveBlock(view.state, at)
    && canInsertChildren(view.state, resolved.depth > 0 ? resolved.before() : null);
}

/** 取消不读取样板；确认后才加载，并在写入前重新核对当前目标。 */
export function DetachPatternDialog({ store, id, ref, pos, onClose, announce, opener }: DetachPatternDialogProps) {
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
  const close = (detached = false) => {
    // 点击取消立即作废请求，不能等待父组件下一次渲染才拒绝旧回包。
    lifetime.current++;
    onClose(detached);
    const { view } = store.canvas;
    queueMicrotask(() => {
      if (view.isDestroyed) return;
      if (!detached && opener?.isConnected && !opener.closest("[inert], [hidden]")) opener.focus({ preventScroll: true });
      else view.focus();
    });
  };
  const confirm = async () => {
    if (pending.current) return;
    const { view, codec, patterns } = store.canvas;
    if (view.isDestroyed || !view.editable) return;
    const before = findPatternRef(view.state.doc, id, ref, pos);
    if (before === null || !canDetachPattern(store, before)) {
      setError(__("Segments.CouldNotDetachFromSync"));
      return;
    }
    pending.current = true;
    const generation = lifetime.current;
    setBusy(true); setError(null);
    try {
      let sourceChanged = false;
      const unsubscribe = patterns.subscribe(changed => { if (changed === ref) sourceChanged = true; });
      let tree: BlockTree;
      try { tree = await patterns.readForDetach(ref); }
      finally { unsubscribe(); }
      if (generation !== lifetime.current || view.isDestroyed) return;
      if (sourceChanged) throw new Error(__("Segments.CouldNotDetachFromSync"));
      const current = findPatternRef(view.state.doc, id, ref, pos);
      if (!view.editable || current === null || !canDetachPattern(store, current) || !detachPatternRef(codec, current, tree)(view.state, view.dispatch))
        throw new Error(__("Segments.CouldNotDetachFromSync"));
      view.dispatch(closeHistory(view.state.tr));
      announce(tree.blocks.length === 0 ? __("Pattern.DetachEmpty")
        : sprintf(__("Segments.DetachedFromSyncAndReplacedWithBlocks"), tree.blocks.length));
      close(true);
    } catch (failure) {
      if (generation === lifetime.current) setError(sprintf(__("Segments.CouldNotDetachThePattern"), failure instanceof Error ? failure.message : __("Segments.CouldNotRetrieveTheOriginalPattern")));
    } finally {
      if (generation === lifetime.current) { pending.current = false; setBusy(false); }
    }
  };
  return <Modal title={__("Pattern.DetachTitle")} size="medium" class="npe-pdlg" onClose={() => close()}>
    <p>{__("Pattern.DetachHelp")}</p>
    {error && <p role="alert" class="npe-pdlg__error">{error}</p>}
    <div class="npe-pdlg__actions">
      <Button variant="tertiary" label={__("Common.Cancel")} onClick={() => close()}>{__("Common.Cancel")}</Button>
      <Button variant="primary" label={__("Pattern.DetachConfirm")} disabled={busy} busy={busy} onClick={() => void confirm()}>{__("Pattern.DetachConfirm")}</Button>
    </div>
  </Modal>;
}
