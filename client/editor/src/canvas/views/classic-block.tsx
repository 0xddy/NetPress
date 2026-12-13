import { render } from "preact";
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node as PmNode } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { NodeViewConstructor } from "prosemirror-view";
import { Modal } from "../../app/components/Modal";
import { ClassicEditor } from "../../classic/editor";
import { autop } from "../../classic/html";
import { classicPreview } from "../../classic/preview";
import { bindingsOf } from "../../bindings/service";
import { findById } from "../../serialize/ids";
import { BINDINGS_ATTR } from "../../schema/schema";
import { placeholderBox } from "./chrome";
import type { ViewContext } from "./types";
import "./classic-block.css";

/** 工具栏或画布空态编辑经典区块；detail: { id: string }。 */
export const CLASSIC_EDIT_EVENT = "npe:classic-edit";

/** 经典内容使用白名单预览，模态草稿直到保存才进入画布事务。 */
export function classicView(context: ViewContext): NodeViewConstructor {
  return (initial, view, getPos) => {
    let node = initial;
    let editing = false;
    let destroyed = false;
    let editButton: HTMLButtonElement | null = null;
    let opener: HTMLButtonElement | null = null;
    const dom = document.createElement("div");
    dom.className = "npe-classic";
    dom.contentEditable = "false";
    const modalHost = document.createElement("div");
    const draw = () => {
      dom.dataset["blockId"] = String(node.attrs["id"]);
      const html = String(node.attrs["html"] ?? "");
      if (!html.trim()) {
        const box = placeholderBox({
          icon: "classic",
          title: __("CoreBlocks.Classic"),
          media: true,
          hint: __("ClassicBlock.Placeholder"),
          actions: [{ label: __("ClassicBlock.EditContents"), primary: true, onClick: editEmpty }],
        });
        editButton = box.querySelector("button")!;
        editButton.disabled = !view.editable || !!bindingsOf(node).html;
        dom.replaceChildren(box);
        return;
      }
      editButton = null;
      const frame = classicPreview(autop(html));
      frame.classList.add("npe-classic__preview");
      dom.replaceChildren(frame);
    };
    const close = () => {
      if (!editing) return;
      editing = false;
      render(null, modalHost);
      modalHost.remove();
      if (!destroyed) {
        if (opener?.isConnected && !opener.disabled && view.editable) opener.focus();
        else view.focus();
      }
      opener = null;
    };
    const canEdit = () => !destroyed && view.editable && !bindingsOf(node).html;
    const open = (trigger: HTMLButtonElement | null) => {
      if (editing || !canEdit()) return;
      editing = true;
      opener = trigger;
      const base = node;
      const id = String(base.attrs["id"]);
      document.body.append(modalHost);
      render(
        <ClassicDialog
          attachedTo={context.media.attachedTo}
          html={String(base.attrs["html"] ?? "")}
          onClose={close}
          onSave={(html) => {
            const found = findById(view.state.doc, id);
            // 重绑定、删除或正文并发更改后拒绝覆盖；移动和名称等元数据更新仍可保存。
            if (
              destroyed ||
              !found ||
              found.node.type !== base.type ||
              found.node.attrs["html"] !== base.attrs["html"] ||
              JSON.stringify(found.node.attrs[BINDINGS_ATTR]) !==
                JSON.stringify(base.attrs[BINDINGS_ATTR])
            ) {
              context.announce(__("Classic.ContentChanged"));
              return false;
            }
            if (html !== base.attrs["html"]) {
              // 只更新属性，不替换节点位置；关闭后焦点仍回到被编辑的经典区块。
              view.dispatch(closeHistory(view.state.tr).setNodeAttribute(found.pos, "html", html));
              view.dispatch(closeHistory(view.state.tr));
            }
            close();
            return true;
          }}
        />,
        modalHost,
      );
    };
    const editEmpty = () => {
      const pos = getPos();
      if (pos === undefined || !canEdit()) return;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
      open(editButton);
    };
    const editFromToolbar = (event: Event) => {
      if ((event as CustomEvent<{ id?: string }>).detail?.id === node.attrs["id"]) open(null);
    };
    context.events.addEventListener(CLASSIC_EDIT_EVENT, editFromToolbar);
    dom.addEventListener("mousedown", (event) => {
      if (event.button !== 0 || (event.target instanceof Node && editButton?.contains(event.target)))
        return;
      const pos = getPos();
      if (pos === undefined) return;
      event.preventDefault();
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
      view.focus();
    });
    draw();
    return {
      dom,
      update(next: PmNode) {
        if (next.type !== node.type || next.attrs["id"] !== node.attrs["id"]) return false;
        const changed = next.attrs["html"] !== node.attrs["html"];
        node = next;
        if (changed) draw();
        else if (editButton) editButton.disabled = !canEdit();
        return true;
      },
      selectNode() {
        dom.classList.add("ProseMirror-selectednode");
      },
      deselectNode() {
        dom.classList.remove("ProseMirror-selectednode");
      },
      ignoreMutation: () => true,
      stopEvent: () => true,
      destroy() {
        destroyed = true;
        context.events.removeEventListener(CLASSIC_EDIT_EVENT, editFromToolbar);
        // 删除节点后仍允许作者复制草稿，再自行关闭；绝不写回重新出现的同 ID 节点。
        if (!editing) modalHost.remove();
      },
    };
  };
}

function ClassicDialog({
  attachedTo,
  html,
  onClose,
  onSave,
}: {
  readonly attachedTo?: number | null | undefined;
  readonly html: string;
  readonly onClose: () => void;
  readonly onSave: (html: string) => boolean;
}) {
  const wrap = useRef<HTMLDivElement>(null);
  const editor = useRef<ClassicEditor | null>(null);
  const [full, setFull] = useState(false);
  const [conflict, setConflict] = useState(false);
  useLayoutEffect(() => {
    const root = wrap.current!;
    const container = root.querySelector<HTMLElement>(".npc-container")!;
    const area = root.querySelector<HTMLTextAreaElement>("textarea")!;
    area.value = html;
    const instance = new ClassicEditor(root, container, area, true);
    editor.current = instance;
    root.querySelector<HTMLElement>(".npc-format")?.focus();
    return () => {
      instance.destroy();
      editor.current = null;
    };
  }, []);
  return (
    <Modal
      title={__("Classic.Editor")}
      onClose={onClose}
      size={full ? "fill" : "large"}
      showHeader={false}
      class={`npe-classic-dialog ${full ? "is-fullscreen" : ""}`}
    >
      <div class="npe-classic-dialog__header">
        <h1>{__("Classic.Editor")}</h1>
        <button
          type="button"
          aria-label={full ? __("Classic.ExitFullscreen") : __("Classic.EnterFullscreen")}
          onClick={() => setFull(!full)}
        >
          {full ? "⊡" : "⛶"}
        </button>
        <button type="button" aria-label={__("Common.Close")} onClick={onClose}>
          ×
        </button>
      </div>
      <div
        ref={wrap}
        class="npc-wrap npe-classic-dialog__editor"
        data-np-content-id={attachedTo ?? undefined}
      >
        <div class="npc-container">
          <textarea class="npc-area" aria-label={__("Classic.Html")} />
        </div>
      </div>
      <div class="npe-classic-dialog__footer">
        {conflict && <p role="alert">{__("Classic.ContentChanged")}</p>}
        <button type="button" onClick={onClose}>
          {__("Common.Cancel")}
        </button>
        <button
          type="button"
          class="is-primary"
          onClick={() => {
            if (!onSave(editor.current?.getHtml() ?? html)) setConflict(true);
          }}
        >
          {__("Common.Save")}
        </button>
      </div>
    </Modal>
  );
}
