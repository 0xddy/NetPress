/** 区块锁定弹窗按稳定 ID 编辑当前节点，选项读取已解析继承关系的有效锁。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import { CheckboxControl, ToggleControl } from "../app/sidebar/controls/controls";
import { definitionOf } from "../canvas/blocks";
import { blockEditingMode } from "../canvas/editing-mode";
import { lockAt, setBlockLock } from "../canvas/locks";
import { useEditorState, type EditorStore } from "../ui/store";
import "../tokens/wp.css";
import "../tokens/wp-sidebar.css";
import "../app/components/components.css";
import "./block-lock.css";

export interface BlockLockDialogProps {
  readonly store: EditorStore;
  readonly blockId: string;
  readonly onClose: () => void;
}

/** 锁定移动、移除与容器内部区块。 */
export function BlockLockDialog({ store, blockId, onClose }: BlockLockDialogProps) {
  const state = useEditorState(store);
  const { doc } = state;
  const { view, codec } = store.canvas;
  let pos: number | null = null;
  doc.descendants((node, at) => {
    if (pos !== null) return false;
    if (node.attrs.id === blockId) pos = at;
    return pos === null;
  });
  const node = pos === null ? null : doc.nodeAt(pos);
  const definition = node ? definitionOf(codec, node.type) : undefined;
  const effective = pos === null ? { move: false, remove: false } : lockAt(state, pos);
  const supportsInside = definition?.supports?.templateLock === true;
  // 显式 false 也属于本节点的内部锁设置，关闭开关时才清除它。
  const initialInside = supportsInside && node?.attrs.templateLock != null;
  const [draft, setDraft] = useState<{
    blockId: string;
    move: boolean;
    remove: boolean;
    applyInside: boolean;
  } | null>(null);
  const values =
    draft?.blockId === blockId ? draft : { blockId, ...effective, applyInside: initialInside };
  const { move, remove, applyInside } = values;
  const changed =
    move !== effective.move ||
    remove !== effective.remove ||
    (supportsInside && applyInside !== initialInside);
  const all = useRef<HTMLInputElement>(null);
  const id = useId();
  useLayoutEffect(() => {
    if (all.current) all.current.indeterminate = move !== remove;
  }, [move, remove]);

  if (!node || !definition || definition.supports?.lock === false || pos === null || blockEditingMode(state, pos) !== "default") return null;

  const close = () => {
    onClose();
    view.focus();
  };
  const apply = () => {
    if (!changed) return;
    const insideLock = remove ? (move ? "all" : "insert") : false;
    const templateLock = supportsInside ? (applyInside ? insideLock : null) : undefined;
    if (!setBlockLock(blockId, { move, remove }, templateLock)(view.state, view.dispatch)) return;
    // 锁定命令已隔开之前的编辑，这里再隔开紧接着的正文输入。
    view.dispatch(closeHistory(view.state.tr));
    close();
  };

  return (
    <Modal
      title={sprintf(__("BlockLockDialog.Lock"), definition.title)}
      class="npe-block-lock"
      onClose={close}
    >
      <form
        onSubmit={(event) => {
          event.preventDefault();
          apply();
        }}
      >
        <fieldset class="npe-block-lock__options">
          <legend>{__("BlockLockDialog.ChooseSpecificAttributesToRestrict")}</legend>
          <div class="npe-block-lock__all npe-sb-checkbox">
            <div class="npe-sb-checkbox__field">
              <span class="npe-sb-checkbox__box">
                <input
                  ref={all}
                  id={id}
                  class="npe-sb-checkbox__input"
                  type="checkbox"
                  checked={move && remove}
                  aria-checked={move !== remove ? "mixed" : move && remove}
                  onChange={(event) =>
                    setDraft({
                      ...values,
                      move: event.currentTarget.checked,
                      remove: event.currentTarget.checked,
                    })
                  }
                />
                {(move || remove) && (
                  <span class="npe-sb-checkbox__check" aria-hidden="true">
                    <WpIcon name={move && remove ? "check" : "reset"} size={20} />
                  </span>
                )}
              </span>
              <label class="npe-sb-checkbox__label" for={id}>
                {__("BlockLockDialog.LockAll")}
              </label>
            </div>
          </div>
          <div class="npe-block-lock__option">
            <CheckboxControl
              label={__("BlockLockDialog.DisableMovement")}
              checked={move}
              onChange={(checked) => setDraft({ ...values, move: checked })}
            />
            <WpIcon name={move ? "lock" : "unlock"} size={24} />
          </div>
          <div class="npe-block-lock__option">
            <CheckboxControl
              label={__("BlockLockDialog.PreventRemoval")}
              checked={remove}
              onChange={(checked) => setDraft({ ...values, remove: checked })}
            />
            <WpIcon name={remove ? "lock" : "unlock"} size={24} />
          </div>
        </fieldset>
        {supportsInside && (
          <div class="npe-block-lock__inside">
            <ToggleControl
              label={__("BlockLockDialog.ApplyToAllBlocksInside")}
              checked={applyInside}
              onChange={(checked) => setDraft({ ...values, applyInside: checked })}
            />
          </div>
        )}
        <div class="npe-block-lock__actions">
          <Button variant="tertiary" onClick={close}>
            {__("Common.Cancel")}
          </Button>
          <Button variant="primary" type="submit" disabled={!changed}>
            {__("Linktoolbar.Apply")}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
