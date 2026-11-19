/** 按稳定 ID 编辑区块显示名称，焦点交由 Modal 返回打开前的元素。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import { useApp } from "../app/services";
import { definitionOf } from "../canvas/blocks";
import { blockName, canRenameBlock, setBlockName } from "../canvas/names";
import { useEditorState, type EditorStore } from "../ui/store";
import "../tokens/wp.css";
import "../tokens/wp-sidebar.css";
import "../app/components/components.css";
import "./block-rename.css";

export interface BlockRenameDialogProps {
  readonly store: EditorStore;
  readonly blockId: string;
  readonly onClose: () => void;
}

/** 重命名弹窗沿用 WordPress 的显示名称、清空与保存行为。 */
export function BlockRenameDialog({ store, blockId, onClose }: BlockRenameDialogProps) {
  const { announce } = useApp();
  const { doc } = useEditorState(store);
  const { view, codec } = store.canvas;
  let pos: number | null = null;
  doc.descendants((node, at) => {
    if (pos !== null) return false;
    if (node.attrs.id === blockId) pos = at;
    return pos === null;
  });
  const node = pos === null ? null : doc.nodeAt(pos);
  const allowed = node !== null && canRenameBlock(codec, node);
  const currentName = node ? blockName(node) : "";
  const [draft, setDraft] = useState<{ blockId: string; name: string } | null>(null);
  const name = draft?.blockId === blockId ? draft.name : currentName;
  const changed = name !== currentName;
  const input = useRef<HTMLInputElement>(null);
  const composing = useRef(false);
  const id = useId();

  useLayoutEffect(() => {
    if (allowed) return;
    // 让本次渲染完成后再清掉外壳的弹窗状态，避免留下空模态入口。
    let active = true;
    queueMicrotask(() => {
      if (active) onClose();
    });
    return () => {
      active = false;
    };
  }, [allowed, onClose]);

  useLayoutEffect(() => {
    setDraft(null);
    composing.current = false;
    // 等 Modal 记住打开前的元素并完成初始化，再聚焦名称输入框。
    queueMicrotask(() => {
      input.current?.focus();
      input.current?.select();
    });
  }, [blockId]);

  if (!allowed || !node) return null;

  const save = () => {
    if (!changed || composing.current) return;
    if (setBlockName(codec, blockId, name)(view.state, view.dispatch)) {
      // 命令已隔开之前的编辑，再隔开紧接着的正文输入。
      view.dispatch(closeHistory(view.state.tr));
      announce(
        name === ""
          ? __("BlockRenameDialog.BlockNameResetTo")
          : sprintf(__("BlockRenameDialog.BlockNameChangedTo"), name),
      );
    }
    onClose();
  };

  return (
    <Modal title={__("ListView.Rename")} class="npe-block-rename" onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          save();
        }}
      >
        <label class="npe-block-rename__label" for={id}>
          {__("CreatePatternDialog.DisplayName")}
        </label>
        <input
          ref={input}
          id={id}
          class="npe-block-rename__input"
          type="text"
          autoComplete="off"
          placeholder={definitionOf(codec, node.type)?.title}
          value={name}
          onInput={(event) => setDraft({ blockId, name: event.currentTarget.value })}
          onCompositionStart={() => {
            composing.current = true;
          }}
          onCompositionEnd={() => {
            composing.current = false;
          }}
          onKeyDown={(event) => {
            if (event.key === "Enter" && (event.isComposing || event.keyCode === 229))
              event.preventDefault();
          }}
        />
        <div class="npe-block-rename__actions">
          <Button variant="tertiary" onClick={onClose}>
            {__("Common.Cancel")}
          </Button>
          <Button variant="primary" type="submit" disabled={!changed}>
            {__("Common.Save")}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
