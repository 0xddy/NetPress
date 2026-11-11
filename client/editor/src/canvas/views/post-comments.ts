import { __, type PreviewClient } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import type { Codec } from "../../serialize/json";
import { pluginView } from "./plugin";
import type { ViewContext } from "./types";
import "./post-comments.css";

/** 评论依赖已保存文章；草稿正文、标题与作者不改变评论查询。 */
function savedPostPreview(client: PreviewClient): PreviewClient {
  const identity = () => {
    const context = client.getContext?.();
    return JSON.stringify([context?.contentId, context?.contentType, context?.contentVersion]);
  };
  return {
    render: (block, signal) => client.render(block, signal),
    ...(client.getContext ? { getContext: () => client.getContext!() } : {}),
    ...(client.subscribe
      ? {
          subscribe: (listener: () => void) => {
            let previous = identity();
            return client.subscribe!(() => {
              const current = identity();
              if (current === previous) return;
              previous = current;
              listener();
            });
          },
        }
      : {}),
  };
}

/** 原生加载初态只读显示，不写入节点或正文。 */
function initialHtml(definition: BlockDefinition, node: Node): string {
  const count = definition.name === "core/post-comments-count";
  const attrs = count ? { ...node.attrs, textDecoration: null } : node.attrs;
  // wrapperAttrs 已包含 typographyStyle；计数初态省略装饰，其余排版照常显示。
  const wrapper = wrapperAttrs(definition, attrs);
  const dom = document.createElement("div");
  dom.setAttribute(
    "class",
    [`np-${definition.name.slice(5)} wp-block-${definition.name.slice(5)}`, wrapper.class].filter(Boolean).join(" "),
  );
  if (wrapper.id) dom.setAttribute("id", wrapper.id);
  if (wrapper.style) dom.setAttribute("style", wrapper.style);
  if (["left", "center", "right"].includes(String(attrs.textAlign)))
    dom.style.textAlign = String(attrs.textAlign);
  if (count) dom.textContent = "0";
  else {
    const link = document.createElement("a");
    link.setAttribute("href", "#post-comments-link-pseudo-link");
    link.textContent = __("PostComments.NoComments");
    dom.append(link);
  }
  return dom.outerHTML;
}

/** 共用服务端预览生命周期；绑定视图仍由外围使用完整上下文。 */
export function postCommentsView(context: ViewContext, codec: Codec, definition: BlockDefinition) {
  const filtered = context.plugins
    ? {
        ...context,
        plugins: { ...context.plugins, preview: savedPostPreview(context.plugins.preview) },
      }
    : context;
  const factory = pluginView(filtered, codec, definition, {
    initialHtml: (node) => initialHtml(definition, node),
  });
  return (...args: Parameters<typeof factory>) => {
    const preview = factory(...args);
    preview.dom.addEventListener("click", (event) => {
      if (event.target instanceof Element && event.target.closest("a")) event.preventDefault();
    });
    return preview;
  };
}
