/** 测量字号仅进入画布装饰，不进入正文、复制、保存或撤销历史。 */
import { Plugin, PluginKey, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import type { EditorView } from "prosemirror-view";
import type { Codec } from "../serialize/json";
import { definitionOf } from "./blocks";
import "../../../../src/NetPress.Blocks/Core/fit-text.js";

interface FitRuntime {
  measure(element: HTMLElement, apply: (size: number) => void): number;
}

const key = new PluginKey<ReadonlyMap<string, number>>("fit-text");

/** 检查器读取测量值，仅用于原生的小字号提示。 */
export function fittedFontSize(state: EditorState, id: string): number | null {
  return key.getState(state)?.get(id) ?? null;
}

/** 编辑器与访客复用原生尺寸算法；观察器及临时字号属于单次画布。 */
export function fitTextPlugin(codec: Codec): Plugin<ReadonlyMap<string, number>> {
  return new Plugin<ReadonlyMap<string, number>>({
    key,
    state: {
      init: () => new Map(),
      apply: (tr, previous) => tr.getMeta(key) ?? previous,
    },
    props: {
      decorations(state) {
        const sizes = key.getState(state);
        const decorations: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (definitionOf(codec, node.type)?.supports?.fitText && node.attrs.fitText === true) {
            const size = sizes?.get(String(node.attrs.id));
            if (size)
              decorations.push(
                Decoration.node(pos, pos + node.nodeSize, {
                  style: `font-size:${size}px!important`,
                }),
              );
          }
        });
        return DecorationSet.create(state.doc, decorations);
      },
    },
    view(view) {
      const window = view.dom.ownerDocument.defaultView;
      const runtimeKey = Symbol.for("netpress.fit-text");
      const runtime =
        (window as unknown as Record<symbol, FitRuntime> | null)?.[runtimeKey] ??
        (globalThis.window as unknown as Record<symbol, FitRuntime>)[runtimeKey];
      if (!window || !runtime) return {};
      let frame: number | null = null;
      let destroyed = false;
      let elements: { element: HTMLElement; id: string }[] = [];
      const boxes = new WeakMap<HTMLElement, string>();
      const dimensions = (element: HTMLElement) => `${element.clientWidth}x${element.clientHeight}`;
      const unchanged = (element: HTMLElement | null) => !element || boxes.get(element) === dimensions(element);
      const observer = window.ResizeObserver ? new window.ResizeObserver(() => {
        // 测量中的临时字号也会触发观察器；最终尺寸相同就不再启动下一轮测量。
        if (elements.some(({ element }) => !unchanged(element) || !unchanged(element.parentElement))) schedule();
      }) : null;
      const request =
        window.requestAnimationFrame?.bind(window) ??
        ((callback: FrameRequestCallback) => window.setTimeout(callback, 0));
      const cancel = window.cancelAnimationFrame?.bind(window) ?? window.clearTimeout.bind(window);
      function measure() {
        frame = null;
        if (destroyed) return;
        const sizes = new Map<string, number>();
        for (const { element, id } of elements) {
          if (!element.isConnected || !element.getClientRects().length) continue;
          const original = element.style.getPropertyValue("font-size");
          const priority = element.style.getPropertyPriority("font-size");
          try {
            const size = runtime!.measure(element, (value) => {
              if (value) element.style.setProperty("font-size", `${value}px`, "important");
              else element.style.removeProperty("font-size");
            });
            if (size) sizes.set(id, size);
          } finally {
            if (original) element.style.setProperty("font-size", original, priority);
            else element.style.removeProperty("font-size");
          }
        }
        const previous = key.getState(view.state);
        if (
          sizes.size !== previous?.size ||
          [...sizes].some(([id, size]) => previous?.get(id) !== size)
        )
          view.dispatch(view.state.tr.setMeta(key, sizes).setMeta("addToHistory", false));
        for (const { element } of elements) {
          boxes.set(element, dimensions(element));
          if (element.parentElement) boxes.set(element.parentElement, dimensions(element.parentElement));
        }
      }
      function schedule() {
        if (!destroyed && frame === null) frame = request(measure);
      }
      function refresh(next: EditorView) {
        observer?.disconnect();
        elements = [];
        next.state.doc.descendants((node, pos) => {
          if (!definitionOf(codec, node.type)?.supports?.fitText || node.attrs.fitText !== true)
            return;
          const element = next.nodeDOM(pos);
          if (!(element instanceof window!.HTMLElement)) return;
          elements.push({ element, id: String(node.attrs.id) });
          observer?.observe(element);
          if (element.parentElement) observer?.observe(element.parentElement);
        });
        schedule();
      }
      refresh(view);
      return {
        update(next, previous) {
          if (next.state.doc !== previous.doc) refresh(next);
        },
        destroy() {
          destroyed = true;
          observer?.disconnect();
          if (frame !== null) cancel(frame);
        },
      };
    },
  });
}
