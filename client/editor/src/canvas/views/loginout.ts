/** 登录状态在编辑器中始终显示只读登出示意，不运行账号表单。 */
import { __ } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import type { Codec } from "../../serialize/json";
import { pluginView } from "./plugin";
import type { ViewContext } from "./types";

export function loginoutView(context: ViewContext, codec: Codec, definition: BlockDefinition) {
  const factory = pluginView(context, codec, definition, { initialHtml: node => {
    const element = document.createElement("div");
    const attrs = wrapperAttrs(definition, node.attrs);
    element.className = `np-block-loginout logged-in ${attrs.class ?? ""}`;
    element.style.cssText = attrs.style ?? "";
    element.id = attrs.id ?? "";
    const link = document.createElement("a");
    link.href = "#login-pseudo-link";
    link.textContent = __("PostCommentsForm.LogOut");
    element.appendChild(link);
    return element.outerHTML;
  } });
  return (...args: Parameters<typeof factory>) => {
    const preview = factory(...args);
    preview.dom.addEventListener("click", event => {
      if (event.target instanceof Element && event.target.closest("a")) event.preventDefault();
    });
    return preview;
  };
}
