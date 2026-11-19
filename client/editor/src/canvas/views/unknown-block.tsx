import { __, ServerPreview, sprintf, useServerPreview, type Block, type PreviewClient } from "@netpress/editor-sdk";
import { render } from "preact";
import { useLayoutEffect } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, Plugin } from "prosemirror-state";
import type { EditorView, NodeViewConstructor } from "prosemirror-view";
import { NAME_ATTR, nodeName, VISIBILITY_ATTR } from "../../schema/schema";
import { isId } from "../../serialize/ids";
import { allowsBlockTypes } from "../allowed-blocks";
import { canInsertChildren, canRemoveBlock } from "../locks";
import { button, el } from "./chrome";
import type { ViewContext } from "./types";
import "./unknown-block.css";

const actions = new WeakMap<EditorView, Set<() => void>>();

/** 父级限制和整篇只读状态变化时，PM 可能直接复用未知子块的视图。 */
export function unknownBlockActionsPlugin(): Plugin {
  return new Plugin({
    view(view) {
      const update = () => {
        for (const sync of actions.get(view) ?? []) sync();
      };
      update();
      return { update };
    },
  });
}

function readBlock(json: string): Block | null {
  try {
    const block = JSON.parse(json) as Block | null;
    return typeof block?.type === "string" ? block : null;
  } catch {
    return null;
  }
}

function hasPotentialContent(block: Block): boolean {
  const markup = block.attrs?._netpressWpMarkup;
  return (Array.isArray(block.children) && block.children.length > 0) ||
    (Array.isArray(markup) && markup.some((part) => typeof part === "string" && part.trim() !== ""));
}

function Preview({ block, client, onPaint }: {
  readonly block: Block;
  readonly client: PreviewClient;
  readonly onPaint: (html: string | null) => void;
}) {
  const state = useServerPreview(client, block);
  useLayoutEffect(() => {
    onPaint(!state.loading && state.error === null ? state.html : null);
  });
  if (!state.loading && state.error === null && !state.html?.trim()) return null;
  return <div inert={state.html !== null && state.error === null}>
    <ServerPreview state={state} />
  </div>;
}

/** 未知块保留原始 JSON；只有显式转换才用当前服务端清洗结果替换节点。 */
export function unknownView(context: ViewContext): NodeViewConstructor {
  return (initial, view, getPos) => {
    let node = initial;
    let source: string | undefined;
    let html: string | null = null;
    let destroyed = false;
    const dom = el("div", "npe-unknown");
    dom.contentEditable = "false";
    const warning = el("div", "npe-unknown__warning");
    const message = el("div");
    const preview = el("div", "npe-unknown__preview");
    warning.append(message);
    dom.append(warning, preview);

    const replacement = () => {
      if (destroyed || view.isDestroyed || !view.editable || html === null || !isId(node.attrs.id)) return null;
      const pos = getPos();
      const { state } = view;
      if (pos === undefined || pos < 0 || pos >= state.doc.content.size) return null;
      const $pos = state.doc.resolve(pos);
      const current = $pos.nodeAfter;
      const type = state.schema.nodes[nodeName("core/html")];
      if (!current || current.type !== node.type || current.attrs.id !== node.attrs.id ||
        current.attrs.json !== source || current.attrs.lock?.editing === true || !type ||
        !canRemoveBlock(state, pos) || !canInsertChildren(state, $pos.depth ? $pos.before() : null) ||
        !$pos.parent.canReplaceWith($pos.index(), $pos.index() + 1, type) ||
        !allowsBlockTypes($pos.parent, [type])) return null;
      return { current, html, pos, type };
    };
    const keep = button({
      label: __("UnknownBlock.KeepAsHTML"),
      primary: true,
      onClick() {
        const target = replacement();
        if (!target) return;
        const { current, html, pos, type } = target;
        const next = type.createChecked({
          id: current.attrs.id,
          [NAME_ATTR]: current.attrs[NAME_ATTR],
          [VISIBILITY_ATTR]: current.attrs[VISIBILITY_ATTR],
          html,
        });
        const tr = closeHistory(view.state.tr).replaceWith(pos, pos + current.nodeSize, next);
        view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, pos)).scrollIntoView());
        view.focus();
      },
    });
    keep.classList.remove("np-btn--sm");
    keep.classList.add("npe-unknown__keep");

    const sync = () => {
      if (replacement()) {
        if (keep.parentElement !== warning) warning.append(keep);
      } else if (keep.parentElement === warning) keep.remove();
    };
    const registered = actions.get(view) ?? new Set<() => void>();
    registered.add(sync);
    actions.set(view, registered);

    const draw = () => {
      const json = String(node.attrs.json);
      const blockType = String(node.attrs.type);
      if (dom.dataset.block !== blockType) {
        dom.dataset.block = blockType;
        dom.dataset.blockId = String(node.attrs.id);
        message.textContent = sprintf(__("UnknownBlock.Unavailable"), blockType);
      }
      if (source === json) return;
      source = json;
      html = null;
      sync();
      const block = readBlock(json);
      const client = context.plugins?.preview;
      if (!client || !block || !hasPotentialContent(block)) {
        render(null, preview);
        return;
      }
      // SDK 预览可以在刷新期间保留旧画面；转换只接受最新上下文的成功结果。
      let revision = 0;
      let received: string | null = null;
      const trackedClient: PreviewClient = {
        render(value, signal) {
          const requested = revision;
          return client.render(value, signal, true).then((result) => {
            if (!destroyed && !signal?.aborted && source === json && requested === revision) {
              received = result.html.trim() ? result.html : null;
            }
            return result;
          });
        },
        subscribe(listener) {
          return client.subscribe?.(() => {
            revision++;
            received = null;
            html = null;
            sync();
            listener();
          }) ?? (() => {});
        },
      };
      render(<Preview key={json} block={block} client={trackedClient} onPaint={(painted) => {
        html = painted === received ? received : null;
        sync();
      }} />, preview);
    };

    draw();
    return {
      dom,
      update(next) {
        if (next.type !== node.type || next.attrs.id !== node.attrs.id) return false;
        node = next;
        draw();
        sync();
        return true;
      },
      // 预览按钮自行处理输入；其它区域交给 PM 的节点选择和拖放。
      stopEvent(event) {
        const target = event.target;
        return target === keep || (target instanceof Element && !!target.closest(".npe-preview--error button"));
      },
      ignoreMutation: (record) => record.type !== "selection",
      destroy() {
        destroyed = true;
        registered.delete(sync);
        render(null, preview);
      },
    };
  };
}
