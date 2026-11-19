/** 原生logos-only会暂存并清除图标背景，退出样式后恢复；派生步骤并入原操作历史。 */
import type { Node } from "prosemirror-model";
import { Plugin } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { nodeName } from "../schema/schema";

const FIELDS = [
  "iconBackgroundColor",
  "customIconBackgroundColor",
  "iconBackgroundColorValue",
] as const;
type Background = Readonly<Record<(typeof FIELDS)[number], unknown>>;
function background(node: Node): Background {
  return Object.fromEntries(FIELDS.map((key) => [key, node.attrs[key] ?? null])) as Background;
}
function hasBackground(value: Background): boolean {
  return FIELDS.some((key) => value[key] != null);
}
function logos(node: Node): boolean {
  return (
    node.attrs.style === "logos-only" ||
    String(node.attrs.className ?? "")
      .split(/\s+/u)
      .includes("is-style-logos-only")
  );
}
const INIT = "npe.social-colors-init";

/** 只处理社交父块的样式过渡；快照不写正文，单次undo/redo同时恢复样式及背景。 */
export function socialColorsPlugin(): Plugin {
  const saved = new Map<string, Background>();
  let editor: EditorView | undefined;
  return new Plugin({
    view(view) {
      editor = view;
      let initialized = false;
      let scheduled = false;
      let destroyed = false;
      const initialize = () => {
        if (initialized || scheduled || destroyed || !view.editable) return;
        scheduled = true;
        queueMicrotask(() => {
          scheduled = false;
          if (destroyed || view.isDestroyed || !view.editable) return;
          initialized = true;
          let needed = false;
          view.state.doc.descendants((node) => {
            if (
              node.type.name === nodeName("core/social-links") &&
              logos(node) &&
              hasBackground(background(node))
            )
              needed = true;
            return !needed;
          });
          if (needed)
            view.dispatch(view.state.tr.setMeta(INIT, true).setMeta("addToHistory", false));
        });
      };
      initialize();
      return {
        update: initialize,
        destroy: () => {
          destroyed = true;
          saved.clear();
          editor = undefined;
        },
      };
    },
    appendTransaction(transactions, oldState, state) {
      if (editor && !editor.editable) return null;
      const initial = transactions.some((tr) => tr.getMeta(INIT) === true);
      if (!initial && !transactions.some((tr) => tr.docChanged)) return null;
      const previous = new Map<string, Node>();
      oldState.doc.descendants((node) => {
        if (node.type.name !== nodeName("core/social-links")) return true;
        previous.set(String(node.attrs.id), node);
        return false;
      });
      const present = new Set<string>();
      const tr = state.tr;
      state.doc.descendants((node, pos) => {
        if (node.type.name !== nodeName("core/social-links")) return true;
        const id = String(node.attrs.id);
        present.add(id);
        const before = previous.get(id);
        const wasLogos = !!before && logos(before);
        const isLogos = logos(node);
        const current = background(node);
        if (isLogos && (!wasLogos || initial)) {
          // redo可能已经包含背景清理步骤；此时从过渡前恢复快照。
          saved.set(id, hasBackground(current) ? current : before ? background(before) : current);
          for (const key of FIELDS) {
            if (node.attrs[key] != null) tr.setNodeAttribute(pos, key, null);
          }
        } else if (!isLogos && wasLogos) {
          const restore = saved.get(id);
          if (restore && !hasBackground(current)) {
            for (const key of FIELDS) {
              if (restore[key] != null) tr.setNodeAttribute(pos, key, restore[key]);
            }
          }
          saved.delete(id);
        }
        return false;
      });
      for (const id of saved.keys()) {
        if (!present.has(id)) saved.delete(id);
      }
      return tr.docChanged ? tr : null;
    },
  });
}
