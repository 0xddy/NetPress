/** 区块 HTML 草稿独立于当前选区，仅在明确应用时修改文档。 */
import { __ } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import { applyBlockHtml, blockHtmlSource } from "../canvas/block-html";
import { nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import "./block-html.css";

export interface BlockHtmlDialogProps {
  readonly store: EditorStore;
  readonly blockId: string;
  readonly onClose: () => void;
}

/** 打开时保存原文快照，移动或后台变更均由应用命令按稳定 ID 检查。 */
export function BlockHtmlDialog({ store, blockId, onClose }: BlockHtmlDialogProps) {
  const { view, codec } = store.canvas;
  const [{ original, type }] = useState(() => {
    const target = findById(view.state.doc, blockId);
    return {
      original: target ? blockHtmlSource(codec, target.node) : null,
      type: target?.node.type.name,
    };
  });
  const [source, setSource] = useState(original ?? "");
  const [error, setError] = useState<"invalid" | "conflict" | null>(
    original === null ? "conflict" : null,
  );
  const input = useRef<HTMLTextAreaElement>(null);
  const composing = useRef(false);
  const id = useId();

  useLayoutEffect(() => {
    // 等模态框记录入口焦点后，再将光标移入源码。
    queueMicrotask(() => input.current?.focus());
  }, []);

  const apply = () => {
    if (composing.current) return;
    const result =
      original === null ? "conflict" : applyBlockHtml(view, codec, blockId, original, source);
    if (result === "ok") onClose();
    else setError(result);
  };

  return (
    <Modal
      title={__("BlockHtml.Edit")}
      class="npe-block-html"
      size="large"
      dismissOnEscape={false}
      dismissOnBackdrop={false}
      onClose={onClose}
    >
      <p id={`${id}-description`} class="npe-block-html__description">
        {type === nodeName("core/image")
          ? __("BlockHtml.ImageDescription")
          : type === nodeName("core/table")
            ? __("BlockHtml.TableDescription")
            : __("BlockHtml.Description")}
      </p>
      <label for={id} class="npe-block-html__label">
        {__("BlockHtml.Edit")}
      </label>
      <textarea
        ref={input}
        id={id}
        class="npe-block-html__source"
        value={source}
        spellcheck={false}
        aria-describedby={`${id}-description${error ? ` ${id}-error` : ""}`}
        aria-invalid={error !== null}
        onInput={(event) => setSource(event.currentTarget.value)}
        onCompositionStart={() => {
          composing.current = true;
        }}
        onCompositionEnd={() => {
          composing.current = false;
        }}
      />
      {error && (
        <p id={`${id}-error`} class="npe-block-html__error" role="alert">
          {error === "conflict"
            ? __("BlockHtml.Conflict")
            : type === nodeName("core/image")
              ? __("BlockHtml.InvalidImage")
              : type === nodeName("core/table")
                ? __("BlockHtml.InvalidTable")
                : __("BlockHtml.Invalid")}
        </p>
      )}
      <div class="npe-block-html__actions">
        <Button variant="tertiary" onClick={onClose}>
          {__("Common.Cancel")}
        </Button>
        <Button variant="primary" onClick={apply}>
          {__("Linktoolbar.Apply")}
        </Button>
      </div>
    </Modal>
  );
}
