import { render } from "preact";
import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { NodeViewConstructor } from "prosemirror-view";
import { Button } from "../../app/components/Button";
import { bindingsOf } from "../../bindings/service";
import { HtmlCodeDialog } from "../../media/HtmlCodeDialog";
import { HtmlSandbox } from "../../media/HtmlSandbox";
import { htmlEditingBlocked } from "../../media/html-code";
import { findById } from "../../serialize/ids";
import { HTML_EDIT_EVENT, type ViewContext } from "./types";
import "./html-block.css";

/** 自定义 HTML 的画布和代码草稿共享隔离预览，显式更新时才提交一次历史。 */
export function htmlView(context: ViewContext): NodeViewConstructor {
  return (initial, view, getPos) => {
    let node = initial;
    let destroyed = false;
    let editing = false;
    const dom = document.createElement("div");
    dom.className = "npe-html";
    dom.contentEditable = "false";
    const modalHost = document.createElement("div");
    const allowed = () => {
      const pos = getPos();
      return (
        !destroyed && view.editable && pos !== undefined && !htmlEditingBlocked(view.state.doc, pos)
      );
    };
    const close = () => {
      editing = false;
      render(null, modalHost);
      modalHost.remove();
      if (!destroyed && !view.isDestroyed && document.activeElement === document.body) view.focus();
    };
    const open = () => {
      if (editing || view.isDestroyed || !allowed()) return;
      const base = node;
      const id = String(base.attrs.id);
      const source = String(base.attrs.html ?? "");
      const bindings = JSON.stringify(bindingsOf(base));
      const host = context.plugins?.host;
      const scope = context.plugins?.preview.getContext?.();
      const scopeId = scope?.contentId;
      const scopeType = scope?.contentType;
      const hostId = host?.contentId;
      const hostType = host?.contentType;
      editing = true;
      document.body.append(modalHost);
      render(
        <HtmlCodeDialog
          content={source}
          unfiltered={host?.user.capabilities.includes("html:unfiltered") ?? false}
          onClose={close}
          onSave={(html) => {
            const found = destroyed || view.isDestroyed ? null : findById(view.state.doc, id);
            const currentScope = context.plugins?.preview.getContext?.();
            // 只接收仍属于同一宿主、正文和绑定身份的草稿；节点移动及元数据修改可保留。
            if (
              !found ||
              !allowed() ||
              found.node.type !== base.type ||
              String(found.node.attrs.html ?? "") !== source ||
              JSON.stringify(bindingsOf(found.node)) !== bindings ||
              currentScope?.contentId !== scopeId ||
              currentScope?.contentType !== scopeType ||
              (host &&
                (hostId !== context.plugins?.host.contentId ||
                  hostType !== context.plugins?.host.contentType))
            ) {
              context.announce(__("Html.ContentChanged"));
              return false;
            }
            if (html !== source) {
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
    const receive = (event: Event) => {
      const pos = getPos();
      if (pos !== undefined && (event as CustomEvent<{ pos?: number }>).detail?.pos === pos) open();
    };
    const draw = () => {
      const html = String(node.attrs.html ?? "");
      dom.dataset["blockId"] = String(node.attrs.id);
      render(
        <>
          {html.trim() ? (
            <HtmlSandbox content={html} title={__("Html.Preview")} />
          ) : (
            <div class="npe-html__empty">
              <strong>{__("Html.Title")}</strong>
              <p>{__("Html.Instructions")}</p>
            </div>
          )}
          <Button
            variant={html.trim() ? "secondary" : "primary"}
            disabled={!allowed()}
            onClick={(event) => {
              event.currentTarget.focus({ preventScroll: true });
              open();
            }}
          >
            {html.trim() ? __("Html.EditCode") : __("Html.Editor")}
          </Button>
        </>,
        dom,
      );
    };
    const select = (event: MouseEvent) => {
      if (event.button !== 0) return;
      const pos = getPos();
      if (pos === undefined || destroyed) return;
      event.preventDefault();
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
      view.focus();
    };
    context.events.addEventListener(HTML_EDIT_EVENT, receive);
    dom.addEventListener("mousedown", select);
    draw();
    return {
      dom,
      update(next) {
        if (next.type !== node.type || next.attrs.id !== node.attrs.id) return false;
        node = next;
        draw();
        return true;
      },
      selectNode: () => dom.classList.add("ProseMirror-selectednode"),
      deselectNode: () => dom.classList.remove("ProseMirror-selectednode"),
      ignoreMutation: () => true,
      stopEvent: () => true,
      destroy() {
        destroyed = true;
        context.events.removeEventListener(HTML_EDIT_EVENT, receive);
        dom.removeEventListener("mousedown", select);
        close();
        render(null, dom);
      },
    };
  };
}
