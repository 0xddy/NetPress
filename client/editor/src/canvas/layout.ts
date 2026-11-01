import { Plugin } from "prosemirror-state";
import { definitionOf } from "./blocks";
import { layoutStyle } from "../schema/layout";
import type { Codec } from "../serialize/json";

/** 原生画布中的布局 CSS 独立于正文，随文档更新并在画布卸载时移除。 */
export function layoutPlugin(codec: Codec): Plugin {
  return new Plugin({
    view(view) {
      const style = view.dom.ownerDocument.createElement("style");
      style.dataset.npLayout = "";
      view.dom.parentElement!.append(style);
      const update = () => {
        const rules = new Set<string>();
        view.state.doc.descendants((node) => {
          const definition = definitionOf(codec, node.type);
          const layout = definition && layoutStyle(definition, node.attrs);
          if (layout) rules.add(`.npe-canvas ${layout.css}`);
        });
        style.textContent = [...rules].join("\n");
      };
      update();
      return {
        update(next, previous) {
          if (!next.state.doc.eq(previous.doc)) update();
        },
        destroy() {
          style.remove();
        },
      };
    },
  });
}
