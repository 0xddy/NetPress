import { Plugin } from "prosemirror-state";
import { definitionOf } from "./blocks";
import { layoutStyle } from "../schema/layout";
import { scopedBlockCss } from "../schema/block-css";
import { scopedElements } from "../schema/elements";
import type { Codec } from "../serialize/json";

/** 原生画布中的布局 CSS 独立于正文，随文档更新并在画布卸载时移除。 */
export function layoutPlugin(codec: Codec): Plugin {
  return new Plugin({
    view(view) {
      const style = view.dom.ownerDocument.createElement("style");
      style.dataset.npLayout = "";
      style.dataset.npBlockCss = "";
      style.nonce =
        view.dom.ownerDocument.querySelector<HTMLElement>("script[nonce], style[nonce]")?.nonce ??
        "";
      view.dom.parentElement!.append(style);
      let scopedCache = new Map<string, ReturnType<typeof scopedBlockCss>>();
      let elementsCache = new Map<string, ReturnType<typeof scopedElements>>();
      const update = () => {
        const rules = new Set<string>();
        const nextCache = new Map<string, ReturnType<typeof scopedBlockCss>>();
        const nextElements = new Map<string, ReturnType<typeof scopedElements>>();
        view.state.doc.descendants((node) => {
          const definition = definitionOf(codec, node.type);
          const layout = definition && layoutStyle(definition, node.attrs);
          if (layout) rules.add(`.npe-canvas ${layout.css}`);
          if (definition?.attributes.elements) {
            const raw = JSON.stringify(node.attrs.elements);
            if (!nextElements.has(raw))
              nextElements.set(
                raw,
                elementsCache.has(raw)
                  ? elementsCache.get(raw)!
                  : scopedElements(node.attrs.elements, ".npe-canvas"),
              );
            const elements = nextElements.get(raw);
            if (elements) rules.add(elements.stylesheet);
          }
          const raw: unknown = node.attrs.customCss;
          if (definition?.attributes.customCss && typeof raw === "string") {
            // 只缓存当前文档仍引用的字符串（包括无效结果），同样式区块与普通打字无需重编译。
            if (!nextCache.has(raw))
              nextCache.set(
                raw,
                scopedCache.has(raw) ? scopedCache.get(raw)! : scopedBlockCss(raw, ".npe-canvas"),
              );
            const scoped = nextCache.get(raw);
            if (scoped) rules.add(scoped.stylesheet);
          }
        });
        scopedCache = nextCache;
        elementsCache = nextElements;
        const stylesheet = [...rules].join("\n");
        if (style.textContent !== stylesheet) style.textContent = stylesheet;
      };
      update();
      return {
        update(next, previous) {
          if (!next.state.doc.eq(previous.doc)) update();
        },
        destroy() {
          scopedCache.clear();
          elementsCache.clear();
          style.remove();
        },
      };
    },
  });
}
